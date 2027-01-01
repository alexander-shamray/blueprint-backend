# Local development environment

[§14.1](../../docs/backend-architecture/14-local-development.md) is the
specification for this directory; this file records what a developer needs
at the keyboard. One command starts the infrastructure:

```bash
docker compose -f deploy/compose/docker-compose.yml up -d --wait
```

| Service | Host port(s) | Credentials |
|---|---|---|
| SQL Server | 1433 | `sa` / `Local_Dev_Pa55w0rd!` — override with `SQL_PASSWORD` |
| Redis (cache) | 6379 | `<service>-svc` / `local-dev-<service>` per service, in `redis/users.conf` (§8.1) |
| Redis (coordination) | 6380 | the same users |
| RabbitMQ | 5672, management http://localhost:15672 | **no login ships** — see below |
| Keycloak | http://localhost:8080 | admin/admin |
| OTel collector | 4317 (OTLP gRPC), 4318 (OTLP HTTP) | — |
| Grafana | http://localhost:3000 | — |

<!-- Removed with: Catalog -->
| Product images | Host port | Credentials |
|---|---|---|
| Object store (S3 API) | 8333 | `<service>-images-svc` / `local-dev-<service>-images` per service, in `object-store/s3.json` (ADR-106) |
| Image edge (public `products/`) | http://localhost:9000 | — |
<!-- /Removed with -->

The credentials are development defaults, documented deliberately (§14.1);
every deployed environment takes its secrets from a vault
([§15.4](../../docs/backend-architecture/15-cicd-deployment.md)). Copy
`.env.example` to `.env` to override one.

**The broker's row is the one that changed, and the management console is the
visible cost.** Since
[ADR-036](../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)
each service authenticates as itself, as `<service>-svc`, whose
passwords are in that service's own file under `services/` beside every other
local default it carries — and
**`guest` is not created at all**. RabbitMQ seeds that account only when it
boots with an empty database and skips it when definitions are imported, which
`rabbitmq/20-commerce.conf` arranges. The broker's database outlives its
container ([§14.1](../../docs/backend-architecture/14-local-development.md)),
and importing definitions does not *delete* a `guest` it already holds, so
`docker compose -f deploy/compose/docker-compose.yml down -v` is what removes
one.

No service account carries a tag, so **nothing here can log into
http://localhost:15672**, and that is the design rather than an oversight —
`administrator` on a shared account is what
[#44](https://github.com/alexander-shamray/blueprint-backend/issues/44) was
about. Inspect the local broker through the container instead, which needs no
account at all:

```bash
docker compose -f deploy/compose/docker-compose.yml exec rabbitmq rabbitmqctl list_queues name messages
docker compose -f deploy/compose/docker-compose.yml exec rabbitmq rabbitmqctl list_exchanges name type
docker compose -f deploy/compose/docker-compose.yml exec rabbitmq rabbitmqctl list_permissions
```

[`runbooks/error-queue.md`](../../docs/runbooks/error-queue.md) drives the
Management API rather than these, and it is written against a **deployed**
broker whose operator credential comes from the vault — not against this one.
The one account here that is not a service's, `dead-letter-operator`, is
tagged `management` and ships with **no password**, so nothing logs in as it
until someone with the container sets one;
[`tools/dead-letters`](../../tools/dead-letters/README.md) runs as it, and its
README says how to set and clear one for the local stack.

**Every port here and in every unit below is published on `127.0.0.1` rather
than on every interface**, which is the control standing in front of those
defaults — `localhost` is what each recipe in this file already types, so the
bind costs them nothing and keeps the stack off the network the laptop is
sitting on.

**A newer major version of SQL Server upgrades the `sql-data` volume at its
first start, and there is no way back.** The databases keep their rows and
their compatibility level, and the version that wrote them no longer starts on
the volume. After checking out a commit that pins the older one, remove that
volume and the databases in it, and no other:

```bash
docker compose -f deploy/compose/docker-compose.yml down
docker volume rm commerce_sql-data
```

**A `sql` container whose engine crashes during its very first start needs a
new volume, not a restart**, since a start on the half-written files crashes
again. The same two commands clear it, at no loss while the volume has never
held a database; a server that has run before is not this case.
[§12.4](../../docs/backend-architecture/12-test-strategy.md) names the fault
and the images that end it.

## What the local Grafana loads

The `grafana` service starts with `deploy/observability/`'s loaded rule file
in its bundled Prometheus and that tree's dashboards in a *Platform*
folder; [its README](../observability/README.md#loading-them) says which file
is left out and why. The rules are Prometheus's, not Grafana-managed, so they
are read through the data source — `/api/v1/provisioning/alert-rules` and the
`grafana` ruler stay empty by design. The first two numbers must be equal:

```bash
curl -s http://localhost:3000/api/prometheus/prometheus/api/v1/rules |
    python -c 'import json,sys; print(sum(len(g["rules"]) for g in json.load(sys.stdin)["data"]["groups"]))'
grep -cE '^\s*- alert:' deploy/observability/alerts/platform-alerts.yaml
curl -s 'http://localhost:3000/api/search?type=dash-db' |
    python -c 'import json,sys; print([d["title"] for d in json.load(sys.stdin)])'
```

A rule reads `"health":"unknown"` until Prometheus first evaluates its group,
and the Compose smoke runs that comparison, over alerting rules, on every
change to either side.

## Application services

[§14.1](../../docs/backend-architecture/14-local-development.md)'s model is
one baseline and one file per deployable unit. `docker-compose.yml` is the
index, and its `include:` list names `infrastructure.yml` — the baseline the
table above covers — and each unit under `services/`, one line apiece. A
unit's first line says what it is and cites its owner, and its `ports:` lines
are where its host ports are allocated, so this lists every unit, each
container it declares and what that container publishes:

```bash
grep -E '^# |^  [a-z-]+:|ports:' deploy/compose/services/*.yml
```

A container with no `ports:` line publishes nothing, and a simulator's
scripted responses are in the README beside its mappings.

**Every application container runs read-only**, with a tmpfs at `/tmp` for the
runtime's diagnostic socket, as the chart's pods do
([ADR-082](../../docs/backend-architecture/adr/ADR-082-every-pod-meets-pod-security-restricted-with-a-read-only-root-filesystem.md)).
That makes the Compose workflow's `up --wait` the test that the images still
run that way: a host that starts writing anywhere else fails here before it
fails in a cluster.

**Every OpenAPI document needs a token**, and that is a decision rather than
an oversight. `MapOpenApi()` carries no authorization metadata, so the
deny-by-default fallback
([ADR-030](../../docs/backend-architecture/adr/ADR-030-authorization-is-deny-by-default-in-the-building-block.md))
answers 401 to an anonymous request for one: the document enumerates every
route and every schema its service has, and
[§11.2](../../docs/backend-architecture/11-identity-authorization.md) assumes
the network is hostile. The path still exists and still generates — fetch it
with the token *Getting a token* below shows how to obtain.

<!-- Removed with: Catalog -->

```bash
curl -H "Authorization: Bearer $TOKEN" http://localhost:5102/openapi/v1.json   # Catalog's
```

<!-- /Removed with -->

The health probes stay anonymous, because the kubelet carries no token
([§13.5](../../docs/backend-architecture/13-observability.md)).

The gateway is the single entry point for external clients
([§10.1](../../docs/backend-architecture/10-api-gateway.md)), so a route is
reachable two ways here — and the two are not equivalent.

<!-- Removed with: Catalog -->

```bash
curl http://localhost:5102/v1/catalog/products     # the service, directly
curl http://localhost:5000/api/v1/catalog/products # through the gateway
```

<!-- /Removed with -->

The edge adds `/api`, which the gateway strips before forwarding, and applies
what the service does not: the rate limit and the CORS policy. A correlation ID
is every host's: a supplied `X-Correlation-Id` is kept when it is a plausible
identifier — up to 128 characters of letters, digits, `-` and `_` — and any
other value is replaced with a fresh one rather than echoed, exactly as a
missing one is (§10.4).

A route in §10.2's file whose service is not running answers 502 on that
path and costs nothing else; the two configuration tests over the file are
what let it ship whole.

## Every host in one process

[ADR-226](../../docs/backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)'s
second form is a model of its own, `docker-compose.composite.yml`: the same
baseline, the same migrators, and one service, `composite`, in place of every
unit's host. One flag is the switch, in either direction:

```bash
# From the repository root. --remove-orphans stops the other form's containers,
# since both models are the project `commerce` and publish the same ports.
docker compose -f deploy/compose/docker-compose.composite.yml up -d --build --wait --remove-orphans
docker compose -f deploy/compose/docker-compose.yml up -d --build --wait --remove-orphans
```

Everything below reads the same against either: the gateway is on 5000, each
service on the port its unit publishes, and `walk-an-order.sh` is unchanged.
A host's keys are its unit's, each under `Hosts__<service name>__`, and
`Composite__Run__0`, `__1` and so on name the hosts to run when it is not all
of them. `CompositeHost` in `src/Composite/Platform.Composite` owns how a
host reads them, and `HostTableTests` fails on a host this model forgot.

A gRPC hop between two hosts this process runs is answered in process, with
the token the wire would carry and no connection
([ADR-227](../../docs/backend-architecture/adr/ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md),
[ADR-231](../../docs/backend-architecture/adr/ADR-231-a-grpc-call-answered-in-process-carries-the-wires-token-and-its-owner-authenticates-and-authorises-it-amending-adr-227.md)).
`Composite__InProcessGrpc=false` sends every hop over the wire instead, on
the loopback addresses `composite.json` gives each client, so one image can
be compared with itself; a hop to a host `Composite__Run` left out takes
that address either way and needs it overridden to wherever that host runs.
`InProcessGrpc` owns the key, and counts and times both routes on a meter of
its own, which `ProcessTelemetry` exports under the process's name
([ADR-230](../../docs/backend-architecture/adr/ADR-230-in-the-composite-host-one-provider-owns-every-span-and-each-meter-no-hosts-factory-made-adding-to-adr-226.md)).
A trace names each host as the other model's does: `SpanHost` writes on a
span the host that started it, and the collector makes that the span's
resource
([ADR-237](../../docs/backend-architecture/adr/ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)).

<!-- Removed with the last of: Catalog, Inventory -->

## Seeded products

A migrator that seeds sets `Seed__Enabled` and
`DOTNET_ENVIRONMENT: Development`, the two halves of
[§14.3](../../docs/backend-architecture/14-local-development.md)'s gate, so a
fresh stack starts with the rows below. Each is written with the outbox row an
admin's call would stage, so what other services and the BFF keep of it fills
from the same deliveries. The units' start order is what makes those
deliveries arrive, and §14.3 says why.

<!-- /Removed with -->

<!-- Removed with: Catalog -->

`catalog-migrator` seeds the products: `CatalogSeeder` writes each with the
`ProductPublished` row a publish stages, so a seeded id is one an order can
name. It passes neither `Seed__Currency` nor `Seed__PriceFactor`,
the two keys `SeedPricing` reads, so the prices below are the ones it writes.
A local stack that wants another currency or a factor on the amounts sets them
on that unit; `SeedPricing` owns their defaults and what it refuses.

<!-- /Removed with -->

<!-- Removed with: Inventory -->

`inventory-migrator` seeds the stock: `InventorySeeder` writes each count with
the `StockLevelChanged` row a stock-take stages.

<!-- /Removed with -->

<!-- Removed with the last of: Catalog, Inventory -->

A seeder skips an id that already has a row, so a second `up` changes
nothing and an edit to a seeded row survives it;
`docker compose -f deploy/compose/docker-compose.yml down -v` and `up` is the
way back to exactly this table. **This table is the owner of the
seeded ids**: both seeders' tests read it, and a sibling repository cites it
rather than copying it.

| Product id | Name | Price | On hand |
|---|---|---|---|
| `5eed0000-0000-0000-0000-000000000001` | Oak bookshelf | 189.00 EUR | 40 |
| `5eed0000-0000-0000-0000-000000000002` | Linen cushion | 24.50 EUR | 120 |
| `5eed0000-0000-0000-0000-000000000003` | Ceramic mug | 9.90 EUR | 500 |
| `5eed0000-0000-0000-0000-000000000004` | Desk lamp | 39.00 EUR | 75 |
| `5eed0000-0000-0000-0000-000000000005` | Wool throw | 59.00 EUR | 60 |
| `5eed0000-0000-0000-0000-000000000006` | Cast-iron pan | 45.00 EUR | 80 |
| `5eed0000-0000-0000-0000-000000000007` | Glass carafe | 18.00 EUR | 150 |
| `5eed0000-0000-0000-0000-000000000008` | A5 notebook | 6.50 EUR | 400 |
| `5eed0000-0000-0000-0000-000000000009` | Fountain pen | 32.00 EUR | 90 |
| `5eed0000-0000-0000-0000-000000000010` | Walnut tray | 27.00 EUR | 70 |
| `5eed0000-0000-0000-0000-000000000011` | Steel kettle | 49.00 EUR | 55 |
| `5eed0000-0000-0000-0000-000000000012` | Cotton apron | 16.00 EUR | 200 |
| `5eed0000-0000-0000-0000-000000000013` | Bamboo chopping board | 21.00 EUR | 110 |
| `5eed0000-0000-0000-0000-000000000014` | Stoneware bowl | 12.00 EUR | 300 |
| `5eed0000-0000-0000-0000-000000000015` | Wall clock | 35.00 EUR | 45 |
| `5eed0000-0000-0000-0000-000000000016` | Terracotta plant pot | 14.00 EUR | 250 |
| `5eed0000-0000-0000-0000-000000000017` | Reading chair | 320.00 EUR | 2 |
| `5eed0000-0000-0000-0000-000000000018` | Side table | 110.00 EUR | 25 |
| `5eed0000-0000-0000-0000-000000000019` | Jute rug | 140.00 EUR | 15 |
| `5eed0000-0000-0000-0000-000000000020` | Candle set | 19.00 EUR | 180 |
| `5eed0000-0000-0000-0000-000000000021` | Picture frame | 15.00 EUR | 220 |
| `5eed0000-0000-0000-0000-000000000022` | Coat hook | 8.00 EUR | 350 |
| `5eed0000-0000-0000-0000-000000000023` | Storage basket | 26.00 EUR | 130 |
| `5eed0000-0000-0000-0000-000000000024` | Door mat | 22.00 EUR | 0 |

The table runs past one page of the listing's default size, so a cursor is
exercised from the first request, and its last row is out of stock, so a
reservation that fails is one order away.

<!-- /Removed with -->

## Getting a token

<!-- Removed with: Catalog -->

PR-16 closed the gap this file used to name: publishing a product now needs a
bearer token carrying `catalog:write`. **Listing products does not, and that is
permanent** — [§10.2](../../docs/backend-architecture/10-api-gateway.md)'s
`catalog-public` route is GET-only and names `anonymous`, YARP's reserved value
for `AllowAnonymous`, so a product listing is public at the edge and public
here. It used to name no policy at all and mean the same thing; ADR-030's
fallback is what ended that, because a route saying nothing now inherits the
fallback and answers 401. The route says what it means instead — which is the
same reason the OpenAPI documents above changed and this one did not.

<!-- /Removed with -->

The realm ships these logins, all development defaults in the sense §14.1
already uses for `admin/admin` and the broker's service accounts:

| User | Password | Holds |
|---|---|---|
| `demo` | `demo` | `catalog:write`, `catalog:admin`, `orders:write`, `orders:cancel`, `inventory:admin`, `payments:admin`, `orders:saga-read`, `orders:list`, `orders:fulfil`, `exchange:admin` |
| `privacy` | `privacy` | `privacy:erase` and nothing else |
| `browser` | `browser` | nothing — the account that proves a refusal |

<!-- Removed with: Ordering -->

`orders:admin` is grantable and held by **nobody**, deliberately: it overrides
§11.4's ownership check, and the 404 that hides another customer's order stays
demonstrable only while no shipped login can bypass it. `orders:personal-data`
is grantable and held by nobody too, so the staff order list below names no
buyer until somebody is granted it.

<!-- /Removed with -->

<!-- Removed with: Receipts -->

`receipts:admin` is grantable and held by nobody: it opens any order's
receipts, where a customer's token opens their own.

<!-- /Removed with -->

<!-- Removed with the last of: Catalog, Inventory -->

An import permission, `catalog:import` or `inventory:import`, is grantable and
held by nobody because it is a service's and not a person's.

<!-- /Removed with -->

<!-- Removed with: Privacy -->

`privacy:erase` is held by `privacy` alone and not by `demo`, because it
destroys a customer's records and a login that can do it is a decision and not
a default.

<!-- /Removed with -->

```bash
TOKEN=$(curl -s http://localhost:8080/realms/commerce/protocol/openid-connect/token \
    -d grant_type=password -d client_id=web-app \
    -d username=demo -d password=demo |
    python -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
```

<!-- Removed with: Catalog -->

```bash
curl -X POST http://localhost:5102/v1/catalog/products \
    -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
    -d '{"commandId":"'"$(uuidgen)"'","name":"Walnut desk","amount":19.99,"currency":"EUR"}'
```

The same call as `browser` is a 403 and the same call with no header is a 401.
Both are worth running once: they are the difference between a token being
*checked* and a token being *carried*.

<!-- /Removed with -->

<!-- Removed with: Privacy -->

Raising an erasure request about any subject takes `privacy`, because the
gateway's `/api/v1/privacy/` route guards it with `privacy:erase` and `demo`
does not hold that ([ADR-092](../../docs/backend-architecture/adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)).
Sign in as `privacy` with the same password grant, then raise one request
through the gateway for any subject id:

```bash
PRIVACY_TOKEN=$(curl -s http://localhost:8080/realms/commerce/protocol/openid-connect/token \
    -d grant_type=password -d client_id=web-app \
    -d username=privacy -d password=privacy |
    python -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')

curl -X POST http://localhost:5000/api/v1/privacy/erasure-requests \
    -H "Authorization: Bearer $PRIVACY_TOKEN" -H 'Content-Type: application/json' \
    -d '{"subjectId":"'"$(uuidgen)"'"}'
```

The answer carries the request id; `GET` the same path with `/<id>` appended
shows every holder answering. The same call with the `demo` token is a 403.

A customer asks for their own erasure with any signed-in token and no body, and
the subject is the token's
([ADR-374](../../docs/backend-architecture/adr/ADR-374-a-signed-in-customer-raises-their-own-erasure-request-2897-amending-adr-058-adr-092-and-adr-095.md)).
Every holder erases or anonymises its rows for that login
([Appendix E.6.9](../../docs/backend-architecture/appendix-e-reference-domain.md#e69-personal-data-erasure)),
and the Keycloak account stays:

```bash
curl -X POST http://localhost:5000/api/v1/privacy/erasure-requests/mine \
    -H "Authorization: Bearer $TOKEN"
```

<!-- /Removed with -->

<!-- Removed with: Ordering -->

Ordering takes the same token, and **every** one of its routes needs one —
there is no anonymous half, because an order belongs to somebody where a
product listing does not:

```bash
curl -X POST http://localhost:5101/v1/orders \
    -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
    -d '{"commandId":"'"$(uuidgen)"'",
         "items":[{"productId":"5eed0000-0000-0000-0000-000000000003","quantity":1}],
         "shippingAddress":{"line1":"1 Test Street","city":"Almaty","postalCode":"050000","country":"KZ"},
         "currency":"EUR"}'
```

**`commandId` is required and this recipe did not carry it**, which is a defect
found by running the block rather than by reading it: the call answered 400
with `'Command Id' must not be empty.` `PlaceOrderCommand` opted into
[§8.5](../../docs/backend-architecture/08-caching-redis.md)'s
`IIdempotentCommand` when that behaviour landed, and a client-generated id is
what makes a retried order one order. A fresh one per *intent* — reusing it is
how a retry is recognised, so `uuidgen` belongs on the line that means "place
this order", not on the retry.

<!-- /Removed with -->

<!-- Removed with: Catalog, Ordering -->

**The product id is a seeded one**, from the table above, so the order is
placed once Ordering has consumed that product's events: §6.6's projection
fills `ordering.ProductPrices` from Catalog's events, and an id no Catalog
event names answers 422 `order.products_unavailable`. That is the broker path
working end to end, with Ordering consuming an event Catalog published under
its own account (ADR-036).

<!-- /Removed with -->

<!-- Removed with: Ordering -->

**No cancel call here.** A placed order answers `Results.Ok(guid)`, whose body
is a JSON *string* with the quotes still on it, which `{id:guid}` cannot bind,
so interpolating it into `/v1/orders/$ORDER/cancel` needs `| jq -r .` — a
shell trick rather than the service.

**The saga's own word on an order** is a read, and `demo` holds its permission
(`orders:saga-read`, a staff one: the saga instance carries no customer to
check a caller against). Through the gateway, with `$ORDER` the order's id:

```bash
curl http://localhost:5000/api/v1/orders/$ORDER/saga \
    -H "Authorization: Bearer $TOKEN"
```

It answers the order's `state`, `since` when, and what it `waitsFor`, beside
the saga's own `startedAt` and `cancelReason`.
A 404 is a finalised saga or an order it never saw, since MassTransit deletes
the instance on
finalising. [§9.6](../../docs/backend-architecture/09-messaging.md)'s *Reading
the saga's state* maps each state to the buyer status the BFF should be
showing, so a difference of vocabulary is told from a difference of fact.

<!-- /Removed with -->

<!-- Removed with: Catalog -->

**The category tree** takes `catalog:admin` to grow, which `demo` holds, and
nothing to read; a seller places a product in it, and the listing narrows to
it, as [ADR-298](../../docs/backend-architecture/adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)
says:

```bash
curl -X POST http://localhost:5000/api/v1/catalog/categories \
    -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
    -d '{"commandId":"'"$(uuidgen)"'","name":"Lighting"}'
curl "http://localhost:5000/api/v1/catalog/products?category=<categoryId>"
```

<!-- /Removed with -->

<!-- Removed with: Ordering -->

**Staff's list of every customer's orders** takes `orders:list`, which `demo`
holds. [E.6.15](../../docs/backend-architecture/appendix-e-reference-domain.md#e615-the-staff-order-list)
has its filters:

```bash
curl "http://localhost:5000/api/v1/orders?status=AwaitingPayment&limit=5" \
    -H "Authorization: Bearer $TOKEN"
```

**The packing workspace** takes `orders:fulfil`, which `demo` holds.
[E.6.16](../../docs/backend-architecture/appendix-e-reference-domain.md#e616-the-packing-workspace)
has the claim, the amendment and the packing. The queue is empty until Ordering
runs with `Ordering__Fulfilment__PackingStep=true`, since an order is otherwise
packed as it is confirmed:

```bash
curl http://localhost:5000/api/v1/packing/orders -H "Authorization: Bearer $TOKEN"
```

<!-- /Removed with -->

<!-- Removed with: Catalog, Inventory, Ordering, Payments, Shipping -->

## Walking an order

```bash
bash deploy/compose/walk-an-order.sh
```

It places one order as `demo` through the gateway and watches the BFF's read
of it until the goods have left, printing each status as it changes. Exit 0
means the BFF said `dispatched` or `delivered`, so the order crossed every
service and every host that §3.2 puts on the fulfilment path. Exit 1 means it
ended anywhere else or ran out of time. `PRODUCT` picks the seeded id, and
the last row of the table above, the door mat, is the walk that ends
`out_of_stock`.

**Run it after `up` on a stack you mean to trust.** The Compose workflow
checks the model, the start order and the health probes, and it places no
order: it runs only when this tree or a host's start-up files change, so it
would miss the service changes a walk is for. The CI half is the journey
test of `Platform.IntegrationTests`
([§12.1](../../docs/backend-architecture/12-test-strategy.md)): it runs in
the integration stage's `platform` shard, which no service name selects, over
hosts it starts itself rather than over this stack.

<!-- /Removed with -->

## Overrides, and hosts outside Compose

Run `docker compose -f deploy/compose/docker-compose.yml down -v` first on a
machine that has applied an earlier draft of a migration: its row stays in
`__EFMigrationsHistory` on the named volume, and the migrator then applies
nothing and reports success.

Override connection strings with `<SERVICE>_CONNECTION` /
`<SERVICE>_MIGRATOR_CONNECTION` — one pair per service, every one commented out
in `.env.example` so the nested `${SQL_PASSWORD:-…}` keeps following an
overridden password rather than freezing it. They default to the `sa` login
above, and only the configuration *keys* differ locally
([§7.1](../../docs/backend-architecture/07-persistence.md),
[§14.2](../../docs/backend-architecture/14-local-development.md)).

To run the infrastructure alone — services on the host, under a debugger —
apply the override (§14.1):

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.infra-only.yml up -d --wait
```

<!-- Removed with: Ordering -->

To watch the saga's expiry branches by hand, add the override that cuts its
configured waits to seconds (§14.1, ADR-128); never to a deployed release. The
wait for a new price still ends when the order says:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.short-timeouts.yml up -d --wait
```

<!-- /Removed with -->

For a client suite that has to meet an expired token, add the override that
shortens `web-app`'s access tokens to the seconds it names (§14.1); never to
a deployed release. `up` without it recreates Keycloak at the realm's
lifetime. No host refuses a revoked session's token before it expires
(§10.1, ADR-033):

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.short-access-token.yml up -d --wait
```

<!-- Removed with: Ordering -->

To price orders through a pricing service instead of Ordering's built-in rule,
add the override that starts its simulator and points Ordering at it (§14.1,
ADR-347); never to a deployed release. `up` without it goes back to the rule.
[`pricing-simulator/README.md`](pricing-simulator/README.md) has the codes and
postal codes that script an answer:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.external-pricing.yml up -d --wait
```

<!-- /Removed with -->

<!-- Removed with: Exchange -->

To have Exchange read products, prices and stock from a simulated ERP and send
it the sales, add the override that names it and starts it (§14.1, ADR-368,
ADR-370); never to a deployed release. `up` without it stops the exchange and
keeps what it imported; what is packed meanwhile is never sent.
[`erp-simulator/README.md`](erp-simulator/README.md) has what the ERP holds and
how a location is handed over to it:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.external-erp.yml up -d --build --wait
```

<!-- /Removed with -->

For the stress run in
[`deploy/observability/README.md`](../observability/README.md#the-stress-run),
add the override that lifts the gateway's limits and the workers' pacing
(§14.1, ADR-157); never to a deployed release. `up` without it is the way
back:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.stress.yml up -d --build --wait
```

A stress run whose k6 is on a second machine adds
`docker-compose.stress-remote.yml` after it, which publishes the gateway,
Keycloak and Grafana on a LAN address as well; that README's *Running it from
a second machine* brings it up and takes it down (ADR-172).

The composite form has its own, `docker-compose.composite.stress.yml`, since
the one above names services that model does not have. It repeats that file's
keys under each host's prefix, and `StressOverrideTests` in
`tests/Platform.Composite.Tests` holds the two alike (ADR-242):

```bash
docker compose -f deploy/compose/docker-compose.composite.yml -f deploy/compose/docker-compose.composite.stress.yml up -d --build --wait
```

A host process reads none of the `environment:` blocks above, so every key a
host refuses to start without, which §14.1 names, has to reach it another way.
Same values, host names in place of service names, and the coordination Redis
on its published port (§14.1).

**`ASPNETCORE_ENVIRONMENT` opens every block that names an authority**, and
each block stands alone rather than as a delta on another shell. No project
here ships a `launchSettings.json`, so `dotnet run` is Production unless
something says otherwise, and `AddJwtAuthentication` refuses a plain-HTTP
authority outside Development (§11.3), so the host does not start. The
container sets the same variable, which is why the Compose path never shows
this. A migrator's block needs no authority, because its job never sees a
token.

<!-- Removed with: Catalog -->

Catalog's, for one:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Catalog='Server=localhost;Database=Catalog;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://catalog-svc:local-dev-catalog@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export ConnectionStrings__RedisCache='localhost:6379,user=catalog-svc,password=local-dev-catalog'
export ConnectionStrings__RedisCoordination='localhost:6380,user=catalog-svc,password=local-dev-catalog'
# Catalog and Ordering each pin their own ports, and on the host both have to
# move. Each declares two Kestrel endpoints — 8080 for REST and a second for
# its gRPC surface, because a cleartext port cannot serve HTTP/1.1 and h2c at
# once — and 8080 on the host belongs to Keycloak, so a host run without these
# two lines fails to bind.
#
# They are the only way to move them: declaring Kestrel:Endpoints at all
# suppresses ASPNETCORE_URLS and ASPNETCORE_HTTP_PORTS entirely, measured
# against both. What still works is the same configuration key from a higher
# provider, which is what these are.
export Kestrel__Endpoints__Rest__Url='http://localhost:5102'
export Kestrel__Endpoints__Grpc__Url='http://localhost:8081'
dotnet run --project src/Services/Catalog/Catalog.Api
```

The failure without them is loud — *Failed to bind to address
http://0.0.0.0:8080: address already in use* — which is the right shape for a
clash between two things that both want a port. It is named here anyway,
because the address it names is Keycloak's and the project it names is the
one being run, and nothing in that message says the two are related.

<!-- /Removed with -->

<!-- Removed with: Ordering -->

Ordering is the same shape with its own key — `ConnectionStrings__Ordering`,
never Catalog's, because `AddOrderingInfrastructure` reads its own name and
`AddSqlServer` throws without it:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Ordering='Server=localhost;Database=Ordering;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://ordering-svc:local-dev-ordering@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export ConnectionStrings__RedisCache='localhost:6379,user=ordering-svc,password=local-dev-ordering'
export ConnectionStrings__RedisCoordination='localhost:6380,user=ordering-svc,password=local-dev-ordering'
# The same two exports Catalog needs, for the same reason and at its own
# numbers: 5101 is the port §14.1 already allocates this service, and 8082
# rather than 8081 because 8081 is where the block above puts Catalog's h2c
# listener — two host processes cannot both hold it.
export Kestrel__Endpoints__Rest__Url='http://localhost:5101'
export Kestrel__Endpoints__Grpc__Url='http://localhost:8082'
dotnet run --project src/Services/Ordering/Ordering.Api
```

<!-- /Removed with -->

The override excludes the `gateway` too, and running that one on the host takes
one more variable: §10.2's destinations are container names, which resolve on
the Compose network and nowhere else, so a host-run gateway has to be told
where the service actually is.

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5000'
export Identity__Authority='http://localhost:8080/realms/commerce'
export ReverseProxy__Clusters__catalog__Destinations__d1__Address='http://localhost:5102/'
export ReverseProxy__Clusters__ordering__Destinations__d1__Address='http://localhost:5101/'
export ReverseProxy__Clusters__inventory__Destinations__d1__Address='http://localhost:5103/'
export ReverseProxy__Clusters__payments__Destinations__d1__Address='http://localhost:5104/'
export ReverseProxy__Clusters__receipts__Destinations__d1__Address='http://localhost:5110/'
export ReverseProxy__Clusters__exchange__Destinations__d1__Address='http://localhost:5114/'
# A hyphen is no shell identifier, so the BFF's two clusters go through env.
env 'ReverseProxy__Clusters__web-bff__Destinations__d1__Address=http://localhost:5200/' \
    'ReverseProxy__Clusters__web-bff-assistant__Destinations__d1__Address=http://localhost:5200/' \
    dotnet run --project src/Gateway/Gateway.Api
```

**Each host-run block that has no `Kestrel:Endpoints` of its own names its
address in `ASPNETCORE_URLS`.** Without it each of them binds Kestrel's default
`http://localhost:5000`, and the second to start fails to bind. The gateway
keeps 5000, the port Compose publishes it on; each host it forwards to takes
the address its cluster above names; and a worker that no host-run peer calls
takes a port nothing else here publishes.

**A destination joins this block with the PR that builds its service**, the
same rule the Compose file's `depends_on` follows: without one a host-run
gateway 502s the exact path the PR exists to stop answering 502.

<!-- Removed with: Privacy -->

**Privacy has no line here, because it has no host-run recipe.** The
infra-only override excludes `privacy-api`, and a host-run gateway still
forwards `/api/v1/privacy/*` to that container name, so the erasure request
above fails at the gateway under this block: raise it against the full Compose
stack.

<!-- /Removed with -->

The BFF is excluded too, and it needs more than an authority — its
projection's database (ADR-051), which the override leaves running and the
excluded `bff-migrator` would have migrated, so run the migrator first with
`ConnectionStrings__BffMigrator` set to the same value and
`DOTNET_ENVIRONMENT=Development`; and the
broker that feeds it, under the BFF's own account (ADR-036):

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5200'
export ConnectionStrings__Bff='Server=localhost;Database=Bff;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://bff-svc:local-dev-bff@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
# Removed with the last of: Catalog, Inventory
# §15.4's three rows of a host that calls a peer under its own grant; ValidateOnStart refuses to boot without all.
export Identity__Client__ClientId='web-bff'
export Identity__Client__ClientSecret='local-dev-secret'
export Identity__Client__Scope='commerce-api'
# /Removed with
dotnet run --project src/BFF/Web.Bff
```

<!-- Removed with: Catalog -->

**That block leaves the BFF's hop pointed at `catalog-api:8081`**, Catalog's
gRPC port rather than its REST one. The name resolves on the Compose network
and nowhere else, so a host-run BFF answers 503 on
`/v1/checkout/quote` until Catalog is reachable under that name. The address is
a literal rather than a configuration key on purpose (§9.7): it is the same
string in Compose and in Kubernetes, and §15.4's rule is that a value which
does not vary is not configuration. A `hosts` entry mapping `catalog-api` to
`127.0.0.1` is the honest local workaround — and note that a host-run
`Catalog.Api` does listen on 8081, because its `appsettings.json` declares both
endpoints and that file overrides `ASPNETCORE_HTTP_PORTS`.

<!-- /Removed with -->

<!-- Removed with: Payments -->

Payments refuses to start without its provider too, read as eagerly as the
authority (§15.4). The override leaves `psp-simulator` running, so a host-run
Payments points at the port it publishes, with the same local key the Compose
unit sets:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5104'
export ConnectionStrings__Payments='Server=localhost;Database=Payments;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://payments-svc:local-dev-payments@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export Payments__DefaultChannel='default'
export Payments__Channels__default__BaseUrl='http://localhost:5190/'
export Payments__Channels__default__ApiKey='local-dev-psp'
dotnet run --project src/Services/Payments/Payments.Api
```

<!-- /Removed with -->

<!-- Removed with: Shipping -->

Shipping's worker refuses to start without `Carrier__BaseUrl`,
`Carrier__ApiKey` and `AddressSource__BaseUrl`, read as eagerly as the
authority, or without the two `Jurisdiction__*` retention windows and
`Fulfilment__GiveUpAge`, validated at start (§15.4) — and it calls a peer, so it
takes the three
`Identity__Client__*` keys as the BFF does
([ADR-052](../../docs/backend-architecture/adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)).
The windows are the made-up ones the Compose unit sets, because a developer's
machine is no jurisdiction and a real window is a deployment's value
([ADR-053](../../docs/backend-architecture/adr/ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
rule 1). The override leaves `carrier-simulator` running, so a host-run worker
points at the port it publishes:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5106'
export ConnectionStrings__Shipping='Server=localhost;Database=Shipping;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://shipping-svc:local-dev-shipping@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export Identity__Client__ClientId='shipping-worker'
export Identity__Client__ClientSecret='local-dev-shipping-secret'
export Identity__Client__Scope='commerce-api'
export Carrier__BaseUrl='http://localhost:5191/'
export Carrier__ApiKey='local-dev-carrier'
export AddressSource__BaseUrl='http://localhost:8082'
export Jurisdiction__AddressRetention='11.00:00:00'
export Jurisdiction__TrackingRetention='23.00:00:00'
export Fulfilment__GiveUpAge='3.00:00:00'
dotnet run --project src/Services/Shipping/Shipping.Worker
```

**This hop is not the BFF's.** That block leaves its address on the Compose
network because §9.7 makes the pricing hop's address a literal rather than a
key; this one is a configuration key (§15.4), so a host-run worker points it
at a host-run Ordering and needs no `hosts` entry. `AddressSource__BaseUrl` is
the h2c endpoint Ordering's block above moves off Catalog's, because two host
processes cannot hold one port.

<!-- /Removed with -->

<!-- Removed with: Receipts -->

Receipts refuses to start without its fiscal channel, the seller its receipts
name and how long it keeps them (§15.4, ADR-053, ADR-357). The override leaves
`receipt-simulator` running, whose scripted answers are in
[`receipt-simulator/README.md`](receipt-simulator/README.md), so a host-run
Receipts points at the port it publishes:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5110'
export ConnectionStrings__Receipts='Server=localhost;Database=Receipts;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://receipts-svc:local-dev-receipts@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export Fiscal__BaseUrl='http://localhost:5194/'
export Fiscal__ApiKey='local-dev-fiscal'
export Fiscal__SellerName='Example Shop'
export Fiscal__SellerTaxId='000000000'
export Jurisdiction__ReceiptRetention='1021.00:00:00'
dotnet run --project src/Services/Receipts/Receipts.Api
```

<!-- /Removed with -->

<!-- Removed with: Exchange -->

Exchange needs nothing beyond the lines every host does, and calls no ERP
until `Exchange__Mode` names one:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS='http://localhost:5114'
export ConnectionStrings__Exchange='Server=localhost;Database=Exchange;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://exchange-svc:local-dev-exchange@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
dotnet run --project src/Services/Exchange/Exchange.Api
```

<!-- /Removed with -->

`Cors__Enabled` and `Ingress__Enabled` are both absent above and both default
to off, which is the shape the flags are written for — off is a valid
topology, on-but-unconfigured is not, and the host refuses to start in the
second state rather than starting into it.

The override excludes each migrator as well as its host, so a schema is
nobody's job until it is run — on the host, under the *other* connection
string, because §7.1 keeps the two identities apart even where the local login
is one.

<!-- Removed with: Catalog -->

```bash
export ConnectionStrings__CatalogMigrator='Server=localhost;Database=Catalog;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export DOTNET_ENVIRONMENT=Development   # the job host's default is Production, where ADR-079 refuses that string
dotnet run --project src/Services/Catalog/Catalog.Migrator
```

<!-- /Removed with -->

## Keeping the third-party images current

Dependabot's docker-compose ecosystem reads files named for Compose in the
directory it is given and does not follow `include`, so it sees none of the
images in `infrastructure.yml` or `services/`. `images/Dockerfile` mirrors
them as `FROM` lines, which its docker ecosystem does read, and
`images/test_images.py` holds the mirror equal to the Compose files, in CI
through `compose-images.yml`. A Dependabot bump of one line is then a red
pull request until every file that holds that image moves with it, the
WireMock.Net pin's other homes included
([§14.1](../../docs/backend-architecture/14-local-development.md)), and an
image added to a Compose file is a red one until it is mirrored. Every
mirrored image names a release, the two Redis instances included, so each of
them moves only through a reviewed bump. Keycloak is not mirrored: Compose
builds it from `deploy/keycloak/phone-sign-in/Dockerfile`, which the docker
ecosystem reads in its own directory, and that build takes the Maven
project's `keycloak.version` from the same line.
