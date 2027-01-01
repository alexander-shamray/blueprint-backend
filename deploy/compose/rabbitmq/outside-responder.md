<!-- Removed with: Privacy -->
# Name a responder outside the platform

The responder's name is its service's, and is no longer than
`ErasureRequest.MaxResponderLength`.

1. **Give it its account**, steps 1 to 3 of
   [the accounts' page](README.md#give-a-service-outside-the-platform-its-account),
   with the part that answers erasure requests. Where that is all it does, start from
   [`outside-responder.json`](outside-responder.json). The examples are for a
   customer's holder. A worker's names `WorkerPersonalDataDeleteRequested` where
   they name `PersonalDataDeleteRequested`, and one that holds both names both
   ([ADR-276](../../../docs/backend-architecture/adr/ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)).

2. **Deploy the service**, connected as `loyalty-svc`. On a durable queue named
   `loyalty-privacy` it consumes the request for each kind of subject it holds,
   and the close:

   - `PersonalDataDeleteRequested` for a customer,
     `WorkerPersonalDataDeleteRequested` for a worker: it erases what it holds
     for `SubjectId` by
     [§11.7](../../../docs/backend-architecture/11-identity-authorization.md)'s
     rules, then sends `PersonalDataDeleteCompleted` with the `RequestId`, its
     own name and the number of records to `exchange:privacy-completions`. A
     `queue:` address is refused, since it binds Privacy's queue. A worker's
     holder that the law has keep a record also gives `RetainedUntil`, by
     ADR-276's rules.
   - `PersonalDataDeleteClosed`: it records the close, and from then on ignores
     a late copy of that request
     ([ADR-139](../../../docs/backend-architecture/adr/ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md)).

   The contracts are in the `Blueprint.Common.Contracts` package
   ([ADR-263](../../../docs/backend-architecture/adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)).

3. **Then name it in the responder set** of each kind it holds, once its queue
   exists. A customer's goes in `Privacy:Responders`: in a deployment, add it
   to `privacy.responders` in the Privacy chart's values, beside the platform's
   holders. A worker's goes in `Privacy:WorkerResponders`, the chart's
   `privacy.workerResponders`, with `privacy.workerRetentionLimit` beside it;
   while that set is empty, a request about a worker is refused (ADR-276), and
   the rollout keeps it empty until no track predates the subject kind
   ([ADR-287](../../../docs/backend-architecture/adr/ADR-287-a-workers-holders-and-retention-limit-are-privacy-chart-values-held-empty-by-adr-126-2512.md)).
   Locally, set the next free index in a Compose file of your own, given after
   the platform's with a second `-f`. The index below is a
   customer's holder; a worker's is `Privacy__WorkerResponders__0`, with
   `Privacy__WorkerRetentionLimit` beside it, `00:00:00` for none, or the
   host does not start
   ([ADR-289](../../../docs/backend-architecture/adr/ADR-289-an-unset-workers-retention-limit-is-refused-at-start-once-a-workers-holder-is-named-2584-amending-adr-287.md)):

   ```yaml
   services:
     privacy-api:
       environment:
         Privacy__Responders__6: "loyalty"
   ```

   A request already open keeps the set it was raised with. To have one wait for
   the new responder, amend it and reissue it, as
   [the runbook](../../../docs/runbooks/erasure-overdue.md) shows.

## When the responder is absent

Nothing checks that a named responder runs. The request is raised, and the other
holders erase and answer.

| The responder | What happens to the request |
|---|---|
| Was deployed and is down | Its queue keeps the request, and it answers when it is back. A late answer counts |
| Was never deployed, or its queue was deleted | The broker keeps no copy for it. Once it is deployed, the request has to be reissued |
| Has been retired | It does not close until an operator removes the name from it |

In each case the request goes overdue when `Privacy:CompletionSlo` runs out, and
`ErasureRequestsOverdue` fires, with the responder named in
`privacy.erasure.overdue.missing`. The request does not close, and keeps the
subject's id, until the responder answers or an operator removes its name. A
reissue only asks again and restarts the clock.

To retire a responder, take its name out of the responder sets first, so no new
request waits for it. Keep it running until it has answered the unclosed
requests that name it. Amend one instead only when it holds nothing for that
subject, as [the runbook](../../../docs/runbooks/erasure-overdue.md) requires.
Then delete its queue, which otherwise goes on collecting subjects' ids, and its
account.
