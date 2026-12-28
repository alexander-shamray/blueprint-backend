# Runbook — orders stopped

| | |
|---|---|
| Alert | `BusinessVolumeDrop`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | `orders.placed` per hour down > 50% against the same hour last week, when that hour had orders enough to compare |
| Signal | `OrderMetrics`, recorded by `OrderSummaryProjection` ([§13.3](../backend-architecture/13-observability.md)) |
| Owner | The service team ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Orders have stopped, or nearly. **This is the most valuable alert in §13.6**
because it catches a category of failure no technical metric detects: every
service healthy, no 5xx, no lag, no exception — and no orders.

Week-over-week rather than a fixed floor, because a volume alert with no
seasonality model is the first pager people mute. Tuesday 03:00 is quiet and
that is not an incident. The rule also asks last week's hour for a smallest
number of orders, because half of a handful is chance: **a platform that sells
less than that in an hour gets no page from this rule**, day or night.

## Rule out "it is real" last, not first

The temptation is to assume a marketing change or a quiet day. Check the
technical causes first — they are cheap to eliminate and expensive to miss.

## 1. Can customers reach the platform at all?

```promql
sum by (service_name) (rate(http_server_request_duration_seconds_count[5m]))
```

- **Traffic collapsed too** — this is an availability incident wearing a
  business costume. Check DNS, the ingress, and the gateway's own health.
  Nothing downstream matters until requests arrive.
- **Traffic normal, orders down** — the funnel is breaking *inside* the
  platform. Continue.

## 2. Is it authentication?

An identity provider that stops issuing tokens produces a platform full of 401s
and no orders, with every service reporting perfect health.

```promql
sum by (service_name) (
  rate(http_server_request_duration_seconds_count{http_response_status_code="401"}[5m])
)
```

A spike in 401s points at Keycloak, a rotated signing key, or a realm change.
§11.4's per-service re-validation means every service rejects independently, so
this shows up everywhere at once.

## 3. The 422 that is the worked case

**This is the failure §6.6 and §13.6 both single out, and it is the reason the
alert exists.** `ordering.ProductPrices` has no row for a product; every order
containing that product is **refused by the domain**; the customer gets a 422
`order.products_unavailable`. No exception, no 5xx, no lag — nothing else in the
system registers a problem.

```promql
sum by (service_name, http_route) (
  rate(http_server_request_duration_seconds_count{http_response_status_code="422"}[5m])
)
```

**Not a 400, and the difference is where you look.** §10.5 maps `Error.Rule` to
422 and `ValidationException` to 400 — the request is well-formed and the
validator passed it, so a 400 dashboard shows a path this request never took.

If 422s are up, go to the projection, and look up a product a refused order
asked for by its id. Ordering prices a line only from a row in the order's
currency with `IsAvailable = 1`, so the refusal is one of two rows:

```sql
SELECT ProductId, Currency, IsAvailable, UpdatedAt
FROM ordering.ProductPrices
WHERE ProductId = @ProductId;

SELECT
    Prices     = COUNT(*),
    LastUpdate = MAX(UpdatedAt)
FROM ordering.ProductPrices;
```

No row in the order's currency, or one with `IsAvailable = 0`, is the
projection refusing that product. Ask Catalog whether it is listed and priced
in that currency: if it is, its event has not arrived. `UpdatedAt` is the
Catalog event's `OccurredAt`, not when the row arrived, so a quiet catalogue
reads an old `LastUpdate` with a healthy feed, and a republish keeps its
original stamps. An old `LastUpdate` beside a product Catalog has changed since
it means Catalog's events stopped arriving. That is
[`outbox-broker.md`](outbox-broker.md) on the **Catalog** side, or the
`ordering-catalog-events` endpoint on this side. **`PriceCopyLate` will not have
told you of a price that never arrived**: it counts changes that came late, and
one that has not come is not among them. Its page,
[`price-copy-late.md`](price-copy-late.md), names the alerts that can.

An empty table is worse and means the projection never ran. §6.6 records that
this projection has no rebuild path of its own: Ordering holds no source of
truth for prices, so recovery is Catalog republishing
([ADR-090](../backend-architecture/adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
which carries each product's **original** `OccurredAt`, because a fresh one
re-lists everything ever discontinued.

### Republishing the catalogue

The run is Catalog's migrator image with `Republish__Enabled=true`. It
migrates nothing and stages the catalogue on the Broker lane, so it is safe to
run against a live Catalog, and Ordering's guards make a row it already holds a
no-op. **It takes the runtime connection string, not the migrator's**: the
migrator login has no read role, and the run needs no DDL. Locally, from
`deploy/compose`, export `ConnectionStrings__Catalog` as `catalog-api`'s block
in `services/catalog.yml` sets it, then pass it through:

```bash
docker compose run --rm -e Republish__Enabled=true -e ConnectionStrings__Catalog catalog-migrator
```

In a cluster nothing runs it for you: the pre-upgrade hook stays a migration.
Start a one-off Job from the migrator image the chart's migration Job uses,
with the flag set, the **runtime** Secret (`database.runtimeSecretRef`) and the
pod labels of `commerce.migrationPodLabels`, which are what the migrator's
network policy selects. The Compose command above has been run; this Job has
not been run against a cluster.

```yaml
containers:
  - name: republish
    image: <registry>/catalog-migrator:<tag>
    env:
      - { name: Republish__Enabled, value: "true" }
      # - { name: Republish__Id, value: "<guid>" }   # one product only
      - name: ConnectionStrings__Catalog
        valueFrom: { secretKeyRef: { name: <database.runtimeSecretRef.name>, key: <its key> } }
```

The run logs how many products and rows it staged and exits 0. It exits 1,
staging nothing, when `Republish__Id` names no published product, a draft
included (ADR-292), and the host refuses a value that is not a GUID rather
than republishing everything. Then:

- **Wait for the lane to drain** before anything else: the rows the
  dispatcher can still claim fall to zero. Count only those below
  `OutboxDispatcher.MaxAttempts`, the cap
  [`outbox-abandoned.md`](outbox-abandoned.md)'s query spells, since the claim
  skips a row at the cap and the purge never deletes an unprocessed one, so
  a single abandoned row would hold an unfiltered count above zero for ever:
  `SELECT COUNT(*) FROM catalog.OutboxMessages WHERE ProcessedAt IS NULL
  AND Lane = 'Broker' AND Attempts < 10`.
  [`outbox-broker.md`](outbox-broker.md) is the page if it does not fall, and
  a row at the cap is `outbox-abandoned.md`'s, never a reason to run the
  republish again: a second run stages everything again.
- **Expect `DeliveryLagHigh` on Ordering while it drains.** The lag is measured
  from each event's own stamp, so a republished catalogue records lags as old
  as its products. That is the republish and not a fault.
- **Check the repair:** `SELECT COUNT(*) FROM ordering.ProductPrices` equals
  `SELECT COUNT(*) FROM catalog.Products WHERE Status = 'Published'`, one
  price row per published product, since a product's currency is fixed at
  publication (§6.6) and a draft was never announced (ADR-292).

What it cannot do: it replays each product's current state, not the prices it
held on the way, and it announces nothing for a product Catalog has lost.

## 4. Is the outbox moving?

**This one can fire the alert on its own.** `orders.placed` is counted by
`OrderSummaryProjection` off the Local lane, after the order commits, so an
order that committed but was never projected is not counted. Check
`outbox_oldest_age_seconds{lane="Local"}` and the abandoned rows, and if the
lane is stuck or the projection keeps throwing, this is
[`projection-lag.md`](projection-lag.md), not a drop in demand. A stalled
broker lane does not suppress the metric, but often accompanies whatever else
is wrong: [`outbox-broker.md`](outbox-broker.md).

## 5. The client

If the API is answering and the domain is accepting, the funnel is breaking in
front of us: a web or mobile release, a CDN, a third-party payment widget. This
platform's metrics cannot see any of it, and saying so early saves an hour of
looking at healthy dashboards.

## 6. Then, and only then, it is real

A campaign ended, a partner switched off, a competitor undercut. Record it and
consider whether the threshold should learn from it — but do not reach for this
conclusion until the five checks above are clean, because it is the one
explanation that requires no action and is therefore the most attractive.

## Closing it

The alert clears when volume recovers against last week. If the cause was a
refused-order path, confirm the **422 rate** came down and not merely the order
rate came up — a quiet hour hides an unfixed funnel just as well as a fix does.
