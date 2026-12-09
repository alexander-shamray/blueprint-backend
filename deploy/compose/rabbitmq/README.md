# The broker's accounts

`definitions.json` declares one account for each of the platform's services, and
`check_permissions.py` holds each grant to that service's source
([ADR-036](../../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
This page is for a service that is not in this repository: how it gets an
account of its own, the exchanges of its own context and its bindings to the
platform's events, with no file here edited
([ADR-278](../../../docs/backend-architecture/adr/ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)),
and how one that holds personal data answers an erasure request
([ADR-273](../../../docs/backend-architecture/adr/ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)).

## Give a service outside the platform its account

The service has one name, here `loyalty`, and the rest follows from it. The name
is lower-case letters, digits and hyphens, starts with a letter, and is no
platform service's name, with or without more after a hyphen.

| | For `loyalty` | For `field-sales` |
|---|---|---|
| Its account | `loyalty-svc` | `field-sales-svc` |
| Its queues start with | `loyalty-` | `field-sales-` |
| Its own messages' namespaces start with | `Loyalty.`, as in `Loyalty.Contracts.V1` | `FieldSales.` |

MassTransit names a message's exchange after its namespace and type, so the
namespace is what makes an exchange the service's own. Leave those names as they
are.

1. **Declare the account.** Copy [`outside-service.json`](outside-service.json)
   into your own repository and replace `loyalty` and `Loyalty` throughout. Its
   grant has three parts, and you keep the ones your service needs, in all three
   of `configure`, `write` and `read`:

   | Part | What it is in the file |
   |---|---|
   | Consumes a platform event | The event's exchange in `configure` and `read`, and its `Fault--…--` in `read`. The example consumes `OrderConfirmed`, in both its versions. Name each event you consume in full, never a whole namespace, and in both versions while it has two |
   | Publishes events of its own | `Loyalty\\.` in all three, `Common\\.Contracts:IIntegrationEvent$` in `configure` and `write`, and `Fault--Loyalty\\.` in `read` |
   | Answers erasure requests | `privacy-completions$` and the two `PersonalDataDelete…` events, as in [`outside-responder.json`](outside-responder.json), which is this part alone |

   An event with a second version is published in one or the other, so a
   consumer takes both before the platform changes over
   ([ADR-282](../../../docs/backend-architecture/adr/ADR-282-version-2-of-four-contracts-carries-decimal-quantities-and-a-message-is-published-in-one-version-2485.md)).

   `loyalty-` and the `MassTransit:` names stay whatever the service does. A
   service that keeps a customer's id, which `OrderConfirmed` carries, holds
   personal data and needs the third part too.

   The example has an empty `password_hash`, which logs nobody in. Put the hash
   of a password of your own there, the last line this prints:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec rabbitmq \
       rabbitmqctl hash_password '<password>'
   ```

2. **Check it** from a checkout of this repository, at the version whose
   contracts you build on. The command judges the platform's accounts and every
   file you name, so name all of yours at once:

   ```bash
   py -3.12 deploy/compose/rabbitmq/check_permissions.py <your-file>.json
   ```

   It refuses a part granted by halves, an event the platform does not publish,
   and anything of the platform's or of another file's that no part takes. It
   reads the grant and not your code, so an event your service consumes and the
   grant leaves out is yours to find: the service's bus never becomes ready.

3. **Import it.** The import adds to what the broker holds and is applied after
   the command returns. Locally, the account stays in the broker's database,
   which a `down` and a recreated container keep
   ([§14.1](../../../docs/backend-architecture/14-local-development.md)), so
   repeat the import after a `down -v` and after changing the file:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec -T rabbitmq \
       rabbitmqctl import_definitions < <your-file>.json
   ```

   On a deployed broker, import the same file the way you provision the
   platform's accounts, with a password from your vault.

4. **Connect the service as its account.** Locally, in a Compose file of your
   own, given after the platform's with a second `-f`:

   ```yaml
   services:
     loyalty:
       image: <your-image>
       environment:
         ConnectionStrings__RabbitMq: "${LOYALTY_BROKER}"
       depends_on:
         rabbitmq: { condition: service_healthy }
   ```

   `LOYALTY_BROKER` is `amqp://loyalty-svc:<password>@rabbitmq:5672`, set in
   your shell or your `.env`.

   In a cluster, in a chart of your own, it is the same variable, from a Secret
   of the service's own, `loyalty-rabbitmq` by the platform's naming, whose
   value is an `amqps://` address. No chart of the platform's is edited, and
   none declares an account, an exchange or a binding. A chart that depends on
   this repository's `commerce-common` library sets `broker.enabled` and
   `broker.secretRef`, as `deploy/helm/catalog/values.yaml` does.

5. **Let the service declare its exchanges and bindings.** MassTransit does it.
   When the bus starts, a receive endpoint declares its queue and binds it to
   the exchange of each event it consumes, and the first publish of an event
   declares that event's exchange. No definitions file holds one, and the check
   refuses a file that does.

   Call `UseInboxAndInMemoryOutbox` on every receive endpoint, or
   `UseSourceExchangeCheck` on one that takes the inbox alone. Either adds
   `SourceExchangeFilter`, which refuses a platform event that arrived through
   any exchange but its own or the endpoint's
   ([ADR-191](../../../docs/backend-architecture/adr/ADR-191-a-consumer-takes-a-delivery-only-through-its-types-exchange-or-its-endpoints-own-1684-amending-adr-036.md)).

The account publishes no platform event, and sends no platform command but
`PersonalDataDeleteCompleted`, its answer to an erasure request. It reads no
queue of the platform's. The check also refuses it the events of another service
outside the platform.

## Name a responder outside the platform

The responder's name is its service's, and is no longer than
`ErasureRequest.MaxResponderLength`.

1. **Give it its account**, steps 1 to 3 above, with the part that answers
   erasure requests. Where that is all it does, start from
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
   customer's holder; a worker's is `Privacy__WorkerResponders__0`:

   ```yaml
   services:
     privacy-api:
       environment:
         Privacy__Responders__5: "loyalty"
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
