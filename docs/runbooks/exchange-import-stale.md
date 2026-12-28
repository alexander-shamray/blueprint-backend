# Runbook — the ERP's figures have stopped arriving

| | |
|---|---|
| Alert | `ExchangeImportStale`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | A flow, a location's stock each its own, was last read to its end longer ago than `ImportOptions.StaleAfter`; one never read to its end counts from its `FirstTriedAt`, and every flow is stale while no cycle has ever run |
| Signal | `exchange.import.stale`, from `ExchangeMetrics`, `src/Services/Exchange/Exchange.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Exchange, with whoever runs the ERP's connector ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**The shop is selling by old figures.** Exchange reads products, prices and each
location's stock from the ERP, and the `flow` on the alert has not been read to
its end for longer than `ImportOptions.StaleAfter`, which follows its interval
([ADR-368](../backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).

| `flow` | What a customer meets |
|---|---|
| `stock` | Goods the location's own till has sold since are still offered, so an order may be placed that nobody can fill |
| `prices` | Yesterday's price, which is the one they pay |
| `products` | A new product is not there, and one withdrawn still is |

## What is *not* affected

- **Orders.** They are placed and paid for as before, by the figures there are.
- **Locations whose stock source is not `External`.** No ERP counts them.
- **What was read.** Each page is kept as it is handed over, so a read goes on
  from where it stopped and nothing has to be put back.

## Which flow, and which of four causes

Under `exchange:admin`:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -H @- "$GATEWAY/api/v1/exchange/status"
```

Or against Exchange's database:

```sql
SELECT
    f.Id,
    f.LocationId,
    f.LastReadAt,
    f.FirstTriedAt,
    f.FailingSince,
    f.LastFailedAt,
    f.[Full],
    f.More,
    f.FullStartedAt
FROM exchange.ImportFlows f
ORDER BY f.LastReadAt;
```

| The row | What it is | Where next |
|---|---|---|
| `FailingSince` is set, on every flow | One thing they all need does not answer | *A read that fails* |
| `FailingSince` is set, on some | That flow's own page, or its owner | *A read that fails* |
| `FailingSince` is null, `Full` and `More` are set | A read of everything is under way and is long. `status` shows it as `fullUnderWay` | *A long read* |
| `FailingSince` is null and no read is under way | Nobody is asking, or the connector no longer offers the flow | *Nobody is asking* |

The flows are read one after another, so a slow one delays every flow after it,
and stock is the last.

A row whose `LocationId` is all zeros is stock whose locations Inventory has
never named: Exchange could not ask even once, and *A read that fails* has the
line to look for. It goes when Inventory answers. **No row at all**, for any
flow, is a cycle that has never run: *Nobody is asking*.

## A read that fails

The log has the reason for each failed page:

```logql
{service_name="Exchange.Api"} |= "was not imported"
```

The exception names whose address did not answer, and **the connector and the
two owners look the same on the alert**:

- **The connector's, with no connection, a timeout or a 5xx**: the connector, or
  the ERP behind it, is down. Whoever runs it brings it back.
- **The connector's, with a 401 or a 403**: the key. Put it right as
  [`docs/secrets.md`](../secrets.md) says.
- **`ConnectorFaultException`**: the connector answered something the protocol
  does not have. It is the connector's to mend, with the message as the
  evidence.
- **Catalog's or Inventory's address**: the fault is in this deployment. A 401
  or a 403 is Exchange's own grant, whose Secret is
  `identity.clientSecretRef`.
- **No connection from one environment alone**: the address in `erp.baseUrl`, or
  the peer in `networkPolicy.erp`, in that environment's values.

A read the connector dropped between two pages logs another line, and begins
again from its first page:

```logql
{service_name="Exchange.Api"} |= "no longer holds the read"
```

Where it repeats, the read never ends. It is the connector's to mend.

For stock there is one more line, when Inventory cannot say which locations are
the ERP's:

```logql
{service_name="Exchange.Api"} |= "Inventory did not say which locations another system counts"
```

That is Inventory's fault and no location's. Start at its own health.

## A long read

Each flow is read whole once a day, at `Exchange:Import:FullAt`, and after an
outage. Watch the pages end:

```promql
sum by (flow, outcome) (rate(exchange_import_page_duration_seconds_count[10m]))
```

`taken` above zero is a read that is moving, and the alert clears when it ends,
unless `cursor_lost` recurs beside it: then the read is starting over, and
*A read that fails* has it.
One that is always this long needs larger pages from the connector, or a longer
interval for that flow.

## Nobody is asking

- **A pass fails whole**: `"An import cycle failed"` in the same log, with the
  exception beside it, ordinarily the database.
- **No pod is ready**: the rollout or the cluster. The host refuses to start on
  an ERP that is half configured, and its first log line names the key.
- **The connector stopped offering this flow**: its `GET /v1/capabilities`
  answers `false` for it. Nothing is logged, as a flow not offered is not read.
  Where that was meant, delete the flow's row, or the alert stays:

  ```sql
  DELETE FROM exchange.ImportFlows
  WHERE Id = N'<the flow>';
  ```

  It is read whole if the connector offers it again.

## Until it is mended

Where a location's figures are too old to sell by, disable the location under
`inventory:admin`, which offers none of its goods and leaves the orders it
already holds as they are:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -X PUT -H @- -H "Content-Type: application/json" \
    -d '{"enabled":false}' "$GATEWAY/api/v1/inventory/locations/$LOCATION_ID/enabled"
```

Enable it again once its flow has been read. **Do not change its stock source
instead**: what is packed there meanwhile is then a sale the ERP is never told
of.

## Closing it

The alert clears when each flow has been read to its end. An outage longer than
`Exchange:Import:FullAfterOutage` is followed by a read of everything, with
nothing to ask for. To have one sooner:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -X POST -H @- -H "Content-Type: application/json" \
    -d '{"flow":"stock"}' "$GATEWAY/api/v1/exchange/full"
```

**It can go quiet with nothing read**: no pod is up to read the table, the read
of it fails, which logs *"Exchange gauge"*, or the release no longer names an
ERP. Close it on `lastReadAt`, not on the alert.
