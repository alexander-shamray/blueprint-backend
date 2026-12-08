# The broker's accounts

`definitions.json` declares one account for each of the platform's services, and
`check_permissions.py` holds each grant to that service's source
([ADR-036](../../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
This page is for a service that is not in this repository and holds personal
data: how it answers an erasure request
([ADR-273](../../../docs/backend-architecture/adr/ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)).

## Name a responder outside the platform

The responder has one name, here `loyalty`. It is lower-case letters, digits and
hyphens, starts with a letter, is no longer than
`ErasureRequest.MaxResponderLength`, and is no platform service's name, with or
without more after a hyphen.

1. **Declare its account.** Copy [`outside-responder.json`](outside-responder.json)
   into your own repository and replace `loyalty` throughout. The example has an
   empty `password_hash`, which logs nobody in. Put the hash of a password of
   your own there, the last line this prints:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec rabbitmq \
       rabbitmqctl hash_password '<password>'
   ```

2. **Check it** from a checkout of this repository. The command judges the
   platform's accounts and every file you name, so name all of yours at once:

   ```bash
   py -3.12 deploy/compose/rabbitmq/check_permissions.py <your-file>.json
   ```

3. **Import it.** The import adds to what the broker holds and is applied after
   the command returns. Locally, repeat it whenever the broker's container is
   recreated, after any `down` among others, since the new one starts empty:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec -T rabbitmq \
       rabbitmqctl import_definitions < <your-file>.json
   ```

   On a deployed broker, import the same file the way you provision the
   platform's accounts, with a password from your vault.

4. **Deploy the service**, connected as `loyalty-svc`. On a durable queue named
   `loyalty-privacy` it consumes two events:

   - `PersonalDataDeleteRequested`: it erases what it holds for `SubjectId` by
     [§11.7](../../../docs/backend-architecture/11-identity-authorization.md)'s
     rules, then sends `PersonalDataDeleteCompleted` with the `RequestId`, its
     own name and the number of records to `exchange:privacy-completions`. A
     `queue:` address is refused, since it binds Privacy's queue.
   - `PersonalDataDeleteClosed`: it records the close, and from then on ignores
     a late copy of that request
     ([ADR-139](../../../docs/backend-architecture/adr/ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md)).

   The contracts are in the `Blueprint.Common.Contracts` package
   ([ADR-263](../../../docs/backend-architecture/adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)).

5. **Then name it in the responder set**, once its queue exists. In a deployment
   add it to `privacy.responders` in the Privacy chart's values, beside the
   platform's holders. Locally, set the next free index in a Compose file of
   your own, given after the platform's with a second `-f`:

   ```yaml
   services:
     privacy-api:
       environment:
         Privacy__Responders__5: "loyalty"
   ```

   A request already open keeps the set it was raised with. To have one wait for
   the new responder, amend it and reissue it, as
   [the runbook](../../../docs/runbooks/erasure-overdue.md) shows.

The example's grant is for a service that answers erasure requests and consumes
nothing else of the platform's. The check refuses one that reads other events.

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

To retire a responder, take its name out of `privacy.responders` first, so no
new request waits for it. Keep it running until it has answered the unclosed
requests that name it. Amend one instead only when it holds nothing for that
subject, as [the runbook](../../../docs/runbooks/erasure-overdue.md) requires.
Then delete its queue, which otherwise goes on collecting subjects' ids, and its
account.
