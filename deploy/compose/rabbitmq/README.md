# The broker's accounts

`definitions.json` declares one account for each of the platform's services, and
`check_permissions.py` holds each grant to that service's source
([ADR-036](../../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
This page is for a service that is not in this repository: how it gets an
account of its own, the exchanges of its own context and its bindings to the
platform's events, with no file here edited
([ADR-278](../../../docs/backend-architecture/adr/ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)),
and its Redis user. What one service of the platform offers it has a page of
its own, which goes with that service:

| Page | For a service that |
|---|---|
| [`outside-responder.md`](outside-responder.md) | Holds personal data and answers an erasure request ([ADR-273](../../../docs/backend-architecture/adr/ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)) |
| [`outside-picking.md`](outside-picking.md) | Picks orders, and has them amended and packed ([ADR-338](../../../docs/backend-architecture/adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)) |
| [`outside-address-reader.md`](outside-address-reader.md) | Plans deliveries, and learns where an order goes ([ADR-344](../../../docs/backend-architecture/adr/ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)) |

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
   into your own repository and replace `loyalty` and `Loyalty` throughout. Of
   the parts below, keep the ones your service needs, in all three of
   `configure`, `write` and `read`, and add the ones it needs and the example
   has not:

   | Part | What it is in the file |
   |---|---|
   | Consumes a platform event | The event's exchange in `configure` and `read`, and its `Fault--…--` in `read`. Version 2 of `OrderConfirmed` is `Common\\.Contracts\\.Ordering\\.V2:OrderConfirmed$`. Name each event you consume in full, never a whole namespace, and in both versions while it has two |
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
   personal data, and needs the part that answers erasure requests where the
   platform sends them.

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
those a part above names. It reads no queue
of the platform's. The check also refuses it a write on another outside
service's events, and a read of one the part above does not name.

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
