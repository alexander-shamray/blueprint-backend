# The broker's accounts

`definitions.json` declares one account for each of the platform's services, and
`check_permissions.py` holds each grant to that service's source
([ADR-036](../../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
This page is for a service that is not in this repository: how it gets an
account of its own, the exchanges of its own context and its bindings to the
platform's events, with no file here edited
([ADR-278](../../../docs/backend-architecture/adr/ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)),
its Redis user, how one that holds personal data answers an erasure request
([ADR-273](../../../docs/backend-architecture/adr/ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)),
how one that picks orders has them amended and packed
([ADR-338](../../../docs/backend-architecture/adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)),
and how one that plans deliveries learns where an order goes
([ADR-344](../../../docs/backend-architecture/adr/ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)).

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
   grant has the first three of the parts below. Keep the ones your service
   needs, in all three of `configure`, `write` and `read`, and add the fourth if
   it picks orders:

   | Part | What it is in the file |
   |---|---|
   | Consumes a platform event | The event's exchange in `configure` and `read`, and its `Fault--…--` in `read`. The example consumes version 2 of `OrderConfirmed`. Name each event you consume in full, never a whole namespace, and in both versions while it has two |
   | Publishes events of its own | `Loyalty\\.` in all three, `Common\\.Contracts:IIntegrationEvent$` in `configure` and `write`, and `Fault--Loyalty\\.` in `read` |
   | Answers erasure requests | `privacy-completions$` and the two `PersonalDataDelete…` events, as in [`outside-responder.json`](outside-responder.json), which is this part alone |
   | Amends, packs and ends orders | `ordering-picking-commands$` in `configure` and `write`, never in `read`, as in [`outside-picking.json`](outside-picking.json), which is this part alone |
   | Consumes another outside service's event | What a platform event takes, on the event's full name, as `Rewards\\.Contracts\\.V1:PointsEarned$`, never a group or a whole namespace. Each verb of such a grant is one `^(...)` with no wildcard, class or lookaround. The check needs that service's file beside yours ([ADR-376](../../../docs/backend-architecture/adr/ADR-376-an-outside-account-may-read-another-outside-services-events-2890.md)) |

   Spell each verb in names, `^`, `$`, `|`, groups and `\\.`, every branch
   starting at `^`, as the examples do: the check compares each branch with the
   names the grant is owed, and refuses any other spelling
   ([ADR-378](../../../docs/backend-architecture/adr/ADR-378-an-outside-accounts-grant-is-spelled-in-names-and-compared-branch-by-branch-2907-amending-adr-278.md)).

   A service publishes when its `write` covers its own namespace or the
   interface exchange. One that does neither is asked for no publishing grant.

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
   py -3.14 deploy/compose/rabbitmq/check_permissions.py <your-file>.json
   ```

   It refuses a part granted by halves, a platform event the platform does not
   publish, and anything of the platform's or of another file's that no part
   takes. It reads the grant and not your code, so an event your service
   consumes and the grant leaves out is yours to find: the service's bus never
   becomes ready. A misspelt event of another outside service passes the check,
   which knows none of its types.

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
`PersonalDataDeleteCompleted`, its answer to an erasure request, and the
commands [a picking service](#amend-and-pack-an-order) sends. It reads no queue
of the platform's. The check also refuses it a write on another outside
service's events, and a read of one the part above does not name.

## Amend and pack an order

A picking service that keeps its own tasks tells Ordering what it packed, with
no claim and no person behind it. It needs Ordering to run with the packing step
on, `Ordering__Fulfilment__PackingStep=true`; off, an order is packed as it is
confirmed and every amendment is refused.

1. **Give it its account**, steps 1 to 3 above, with the part that amends and
   packs orders and the part that consumes each of these events it needs, all in
   `Common.Contracts.Ordering` and, but for `OrderCancelled`, in version 2:

   | Event | What it tells the service |
   |---|---|
   | `OrderConfirmed` | An order to pick, with the id of each line |
   | `OrderCancelled` | An order to stop picking |
   | `OrderAmended` | An amendment was applied; or a line you moved is back at its old `LocationId`, since Inventory could not hold it at the new one ([ADR-381](../../../docs/backend-architecture/adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)) |
   | `OrderAmendmentProposed`, then `OrderAmendmentAccepted` or `OrderAmendmentClosed` | The customer is being asked about an amendment, and how that ended. Until it ends, Ordering refuses another amendment and the packing. An acceptance with a `SupplementSequence` ends nothing yet: the `OrderAmended` naming that sequence does, or an `OrderAmendmentClosed` ([ADR-379](../../../docs/backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)) |
   | `OrderPacked` | The order is packed and Shipping takes it on |

2. **Deploy it after Ordering**, at a release whose Ordering declares
   `ordering-picking-commands`. Before that queue exists, a command sent to it
   is lost.

3. **Send to `exchange:ordering-picking-commands`**: `AmendOrder` where what was
   packed differs from the order, under an `AmendmentId` of your own that a
   retry repeats, and `MarkOrderPacked` once the content is final. Where nothing
   of the order was found, send `CancelUnfilledOrder` instead, since an
   amendment that leaves every line at zero is refused; `OrderCancelled` with
   the reason `out_of_stock` is its answer
   ([ADR-394](../../../docs/backend-architecture/adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)).
   Put in its `Revision` the highest `OrderAmended.Revision` you consumed for the
   order, or zero where none came: an order amended since is then not ended, and
   you decide again once that `OrderAmended` reaches you. Leave it out for an
   order that may have been amended before you began to consume the event, whose
   revision you cannot know; the order is then ended whatever was added to it
   ([ADR-433](../../../docs/backend-architecture/adr/ADR-433-a-picking-service-says-which-revision-it-found-nothing-of-3239.md)).
   A line you take from another location is its `LineQuantity` with that
   `LocationId`; if it comes back, offer a replacement. A `queue:`
   address is refused, since it binds Ordering's queue, and so is every other
   queue of Ordering's. Any other message sent there is parked unread.

Nothing answers a command, and a refused one is only logged and counted by
Ordering. Take the events above as the answer, and treat their absence as a
refusal to look into.

The account may amend, pack and end any order, one a packer holds in the packing
workspace included. Where you run both, divide the orders between them
([ADR-330](../../../docs/backend-architecture/adr/ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)).

## Learn where a confirmed order goes

`OrderConfirmed` carries no address, so a service that chooses a stock location
or plans a route when an order is confirmed reads it from Ordering, by the call
Shipping makes: `DeliveryAddresses.Get`, over gRPC. The reply has the address,
its delivery details and, where the customer gave them, the latitude and
longitude as decimal text; each is empty where the order has none. The service
is called `routing` below.

1. **Make it a responder first.** It will hold a customer's address, so it needs
   its account, steps 1 to 3 above, with the part that consumes `OrderConfirmed`
   and the part that answers erasure requests, and
   [its name in the responder set](#name-a-responder-outside-the-platform).
   Nothing checks this: a service that reads addresses and is in no responder
   set keeps them past an erasure, and no request says so.

2. **Create its realm client**, with the one permission the read takes. Locally,
   in the shipped realm:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec keycloak \
       /opt/keycloak/bin/kcadm.sh config credentials \
       --server http://localhost:8080 --realm master --user admin --password admin
   docker compose -f deploy/compose/docker-compose.yml exec -T keycloak \
       bash -s routing-worker < deploy/compose/keycloak/outside-address-reader.sh
   ```

   In Git Bash, set `MSYS_NO_PATHCONV=1` for the first. The second prints the
   client's secret. The realm is in the container, so repeat both after it is
   recreated. In a deployed realm, run the same script where `kcadm.sh` is
   logged in as an administrator, with the realm's name after the client's, and
   put the secret in your vault. The
   [realm gate](../../keycloak/README.md) finds the client by its permission and
   refuses a rollout onto one that is wider, so give it no second permission and
   leave its full scope off. A service that needs another permission has a
   second client for it.

3. **Let it reach Ordering.** The address is `http://ordering-api:8081`, an
   HTTP/2 port that no gateway route reaches. In a cluster the service runs in
   the platform's namespace, its pods labelled `app.kubernetes.io/name: routing`
   and `app.kubernetes.io/part-of: commerce`, and Ordering's network policy
   names it. Helm replaces a list whole, so repeat the two callers the chart
   ships:

   ```yaml
   ordering:
     networkPolicy:
       ingressFrom:
         - { workload: gateway, port: http }
         - { workload: shipping, port: grpc }
         - { workload: routing, port: grpc }
   ```

4. **Copy the contract**,
   [`delivery_addresses.proto`](../../../src/Services/Ordering/Ordering.Api/Protos/delivery_addresses.proto),
   at the version whose images you run, and generate a client from it. A later
   version only adds fields. Send a client-credentials token of the client from
   step 2 as `authorization: Bearer <token>`. Keycloak itself refuses a wrong
   secret, when the token is asked for.

5. **Read once per order**, after `OrderConfirmed` and from a row of your own
   and not inside the consumer, so that an Ordering that is down holds up no
   message. An order's address does not change after it is placed.

   | Answer | What it means | What to do |
   |---|---|---|
   | `OK` | The address | Save it with the reply's `customer_id` and the event's `ErasedUnder` and `OccurredAt` |
   | `NOT_FOUND` | No such order, a cancelled one, or a customer who has been erased | Stop, and delete any copy you have |
   | `UNAUTHENTICATED` | The token has expired, or it is not for `commerce-api` | Ask Keycloak for a new token and try once more; if that is refused too, tell somebody |
   | `PERMISSION_DENIED` | The client lacks the permission, in its scope or on its account | Tell somebody; a retry does not change it |
   | `INVALID_ARGUMENT` | `order_id` is not a GUID with its hyphens | Fix the caller |
   | Anything else | Ordering is down or slow | Try again later |

6. **Erase your copy.** On `PersonalDataDeleteRequested`, delete the addresses
   you hold for `SubjectId`, but for an order whose `ErasedUnder` lists the
   `RequestId`, which was placed after that request. Record the request in the
   same transaction, and then answer. Two more rules close the gaps between your
   read and the request:

   - After you save an address, ask that record whether the customer has been
     erased, and delete the address if so. Leave out the requests in the order's
     `ErasedUnder`, and those that `PersonalDataDeleteClosed` closed more than
     `PersonalDataErasure.ClockMargin` before the event's `OccurredAt`.
     `PersonalDataErasure`, in `Blueprint.Common.Domain`, is the platform's own
     form of the record, and keeps a hash and not the customer's id.
   - Delete an address once its delivery is over, on `OrderCancelled` or after a
     window you choose.

   The entry code and the courier's comment are personal data like the street:
   log none of them, and publish none on the broker.

## Give it a Redis user

A host that calls `AddRedisConnections` needs both of the platform's Redis
instances, the cache and the coordination one, and uses them under a user of its
own, never instances of its own
([ADR-288](../../../docs/backend-architecture/adr/ADR-288-a-service-outside-the-platform-has-a-redis-user-of-its-own-limited-to-its-key-prefix-2571-amending-adr-278.md)).
The user is the broker account's name, `loyalty-svc`, and it reaches only the
keys that start with the host's `ApplicationName` and a colon, which every key
`RedisKeys` writes does
([§8.1](../../../docs/backend-architecture/08-caching-redis.md)).

1. **Declare the user.** Copy
   [`outside-service.conf`](../redis/outside-service.conf) into your own
   repository, replace `loyalty` with the service's name and
   `Loyalty.Api` with its host's `ApplicationName`, and put `><password>` after
   `on`: as it is, it logs nobody in. Change nothing after the key pattern;
   those are a platform service's rules, and when they change the example does.

2. **Mount it locally** into both instances, in the Compose file of your own
   that step 4 above gives after the platform's. Compose resolves a relative
   path in that file against `deploy/compose`, so give your file's absolute
   path:

   ```yaml
   services:
     redis-cache:
       volumes: [ "/abs/path/loyalty-redis.conf:/usr/local/etc/redis/outside/loyalty.conf:ro" ]
     redis-coordination:
       volumes: [ "/abs/path/loyalty-redis.conf:/usr/local/etc/redis/outside/loyalty.conf:ro" ]
   ```

   `users.conf` includes every `.conf` file in that directory, and the next
   `up` recreates both instances. A line Redis cannot parse stops both from
   starting, and the platform's services that use Redis with them, and so does
   a user a platform file already declares, so leave the line as the example
   has it but for the two names and the password. Then connect the service as
   its user:

   ```yaml
   services:
     loyalty:
       environment:
         ConnectionStrings__RedisCache: "${LOYALTY_REDIS_CACHE}"
         ConnectionStrings__RedisCoordination: "${LOYALTY_REDIS_COORDINATION}"
       depends_on:
         redis-cache: { condition: service_healthy }
         redis-coordination: { condition: service_healthy }
   ```

   `LOYALTY_REDIS_CACHE` is
   `redis-cache:6379,user=loyalty-svc,password=<password>`, and
   `LOYALTY_REDIS_COORDINATION` the same with `redis-coordination`, set in your
   shell or your `.env`.

3. **In a deployment**, provision the same line on both Redis deployments, the
   way the platform's users are, with a password from your vault. In a chart
   that depends on `commerce-common`, set `redis.enabled` and
   `redis.secretRef` to a Secret of the service's own, `loyalty-redis`, with
   the two connection strings under its two keys, as
   `deploy/helm/catalog/values.yaml` does, and give `networkPolicy.redis` the
   deployments' addresses.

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
