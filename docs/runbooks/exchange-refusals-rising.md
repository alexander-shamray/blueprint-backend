# Runbook — more of the ERP's records are refused

| | |
|---|---|
| Alert | `ExchangeRefusalsRising`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | The fewest open refusals of a flow over the last day, a read of everything included, are more than there were two days ago |
| Signal | `exchange.import.refusals.open`, from `ExchangeMetrics`, `src/Services/Exchange/Exchange.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Exchange, with whoever runs the ERP's connector ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**Products, prices or figures the ERP holds are not in the shop, and reading
them again has not helped.** Each refused record leaves the shop with what it
had before: a new product is missing, a price or a stock figure is the old one
([ADR-368](../backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
A refusal that the daily read of everything mended is not counted, so what is
counted needs a person.

## What is *not* affected

- **The other records.** Each is taken or refused by itself, and the flow goes
  on past it.
- **The flow.** It is being read; where it is not,
  [`exchange-import-stale.md`](exchange-import-stale.md) is the page.

## One cause, or many

Against Exchange's database, by who refused it and since when:

```sql
SELECT
    Flow = LEFT(r.Flow, CHARINDEX(':', r.Flow + ':') - 1),
    r.Reason,
    Records = COUNT(*),
    FirstSeenAt = MIN(r.FirstSeenAt),
    LastSeenAt = MAX(r.LastSeenAt)
FROM exchange.Refusals r
GROUP BY
    LEFT(r.Flow, CHARINDEX(':', r.Flow + ':') - 1),
    r.Reason
ORDER BY COUNT(*) DESC;
```

The records themselves, with the owner's message, under `exchange:admin`:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -H @- "$GATEWAY/api/v1/exchange/refusals?flow=products"
```

- **One reason on many records since one hour**: a change on one side. A release
  of the connector, or a rule of Catalog's or Inventory's that a release made
  stricter. Compare the hour with both.
- **`exchange.product_unknown`, on prices or stock**: Exchange knows no product
  by that identifier. **Look at the refused products first**: a product that is
  refused has its price and its figures refused after it, so one cause shows
  three times.
- **`exchange.record_malformed`**: the record is not what the protocol gives,
  and no owner was asked. It is the connector's to mend.
- **Any other reason**: the code of Catalog, for products and prices, or of
  Inventory, for stock, and the message says what is wrong with the record. A
  few are ordinary data to correct at the ERP, such as a barcode two products
  share.

## Fix it

**Correct the record at the ERP**, where it came from. A correction made in
Catalog by hand is not how a product the ERP owns is changed, and the next read
would refuse the same record again.

A record that changed is read within its flow's interval, and its refusal is
gone when it is accepted. A record that did not change, because the cause was on
this side, waits for the next read of everything. Ask for one:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -X POST -H @- -H "Content-Type: application/json" \
    -d '{"flow":"products"}' "$GATEWAY/api/v1/exchange/full"
```

Where products were refused, ask for the prices and the stock once the products
have been read.

## Closing it

Close it when the first query no longer has the reason, or when whoever owns the
ERP's data has the list and a date. **The alert clears by itself about a day
after it began, mended or not**: what was new is by then what there was two days
ago. A quiet alert says only that the refusals have stopped growing.
