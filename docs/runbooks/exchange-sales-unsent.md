# Runbook — a sale the ERP has not been told of

| | |
|---|---|
| Alert | `ExchangeSalesUnsent`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | A packed order, a document or a status has waited longer than `ExchangeStats.SaleOverdueAfter` |
| Signal | `exchange.export.overdue`, from `ExchangeMetrics`, `src/Services/Exchange/Exchange.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Exchange, with whoever runs the ERP's connector ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**Goods left a shelf the ERP counts, and the ERP does not know**, so its own
till goes on offering them and its books lack the sale; or it has the sale and
not what became of it. The `waiting` on the alert says how far the sale got
([ADR-370](../backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)):

| `waiting` | What has not happened |
|---|---|
| `order` | The order is packed and its documents are not written |
| `document` | A document is written and the ERP has not answered for it |
| `status` | The ERP has the sale and was not told it was delivered or cancelled |

## What is *not* affected

- **The customer's order.** It is packed, and goes on to the carrier.
- **The other locations.** Each has a lane of its own, and only the documents of
  the same location wait behind this one.
- **The sale itself.** It is kept until it is answered for, and a document sent
  twice is posted once, by its number.

## Which location, and why

Under `exchange:admin`, `GET $GATEWAY/api/v1/exchange/status` gives
`ordersWaiting` and, for each location, `unsent` and `failingSince`. Or against
Exchange's database:

```sql
SELECT
    l.Code,
    l.LocationId,
    l.FailingSince,
    l.Attempts,
    l.NextAttemptAt,
    Unsent = SUM(CASE WHEN d.State = N'Queued' THEN 1 ELSE 0 END),
    StatusesOwed = COUNT(d.NextStatus),
    OldestWrittenAt = MIN(CASE WHEN d.State = N'Queued' THEN d.WrittenAt END)
FROM exchange.SaleLanes l
INNER JOIN exchange.SaleDocuments d
    ON d.LocationId = l.LocationId
WHERE d.State = N'Queued'
    OR d.NextStatus IS NOT NULL
GROUP BY
    l.Code,
    l.LocationId,
    l.FailingSince,
    l.Attempts,
    l.NextAttemptAt
ORDER BY OldestWrittenAt;
```

| What it shows | What it is | Where next |
|---|---|---|
| `waiting` is `order` | Inventory, or the writing of one order | *Documents not written* |
| `FailingSince` is set | The connector does not take this location's documents | *The connector* |
| `FailingSince` is null and `NextAttemptAt` is past | Nobody is sending, or there are more sales than the lane can send | *The worker* |

## Documents not written

```logql
{service_name="Exchange.Api"} |= "no document was written"
```

Inventory did not say which locations the ERP counts, and no document is written
until it does. The exception says why; start at Inventory's own health, and at
Exchange's grant where it is a 401 or a 403.

```logql
{service_name="Exchange.Api"} |= "were not written; the next pass tries again"
```

One order's documents fail, and the line names it. The other orders go on, so
the exception is about that order.

## The connector

```logql
{service_name="Exchange.Api"} |= "Nothing was sent for location"
```

- **No connection, a timeout or a 5xx**: the connector, or that location's ERP,
  is down.
- **A 401 or a 403**: the key, as [`docs/secrets.md`](../secrets.md) says.
- **`FailingSince` set on every lane and no such line**: the connector answers
  `documents` as `false` in its `GET /v1/capabilities`, so nothing is sent to
  it. It offers stock, and one that does has to take documents
  ([`docs/protocols/erp-connector.md`](../protocols/erp-connector.md)).

**Do not clear `erp.baseUrl` to stop the errors.** A release that names no ERP
discards the sales it hears of, and they are never sent. To pause the exchange,
scale the workload to none: the queue keeps them.

**Nothing has to be sent again.** The lane is tried at its `NextAttemptAt`,
within minutes of the last try, and its documents go in the order of their
numbers.

## The worker

- **`"An export pass failed"` in the log**: the exception beside it names the
  cause, ordinarily the database.
- **`unsent` is large and falls**: a backlog after an outage, one document at a
  time. Let it finish.
- **`unsent` is large and grows with no failure**: the connector answers more
  slowly than the location sells. How long a call takes:

  ```promql
  histogram_quantile(0.95, sum by (le) (rate(exchange_export_call_duration_seconds_bucket[10m])))
  ```

- **No pod is ready**: the rollout or the cluster. The orders packed meanwhile
  are on `exchange-events`, which [`queue-backlog.md`](queue-backlog.md) covers.

## Closing it

The alert clears when nothing has waited that long. Close it when `unsent` is
zero for the location. **It can go quiet with a sale the ERP does not have**:

- The document was refused, which
  [`exchange-document-refused.md`](exchange-document-refused.md) reports.
- No pod is up to read the table, or the read fails, which logs *"Exchange
  gauge"*.
- The release no longer names an ERP.
