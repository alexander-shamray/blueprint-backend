# Runbook — a fiscal receipt that was not issued

| | |
|---|---|
| Alert | `ReceiptFailed`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any receipt refused or abandoned in the last hour, by which of the two |
| Signal | `receipts.ended`, from `FiscalMetrics`, `src/Services/Receipts/Receipts.Infrastructure/Fiscal` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Receipts, with whoever runs the fiscal channel ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**A sale or a refund took place and the receipt the law asks for does not
exist.** Receipts asked a fiscal channel for one, or could not put it to any,
and it ended without
([ADR-357](../backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)):

| `outcome` | What happened |
|---|---|
| `refused` | The channel answered that it will not issue this receipt, with a reason, or Receipts could not put it to one |
| `abandoned` | Every try failed until `Fiscal:GiveUpAge` had passed since the first |

**Nothing asks again.** A jurisdiction may give a time limit, counted from the
payment and not from this alert.

## What is *not* affected

- **The orders.** The goods and the money are where they should be, and no
  customer is waiting on a page.
- **The other receipts.** Each is asked for on its own, so one that is refused
  holds back none but the refunds of its own order.

## One order, or the channel

List what failed, against Receipts' database:

```sql
SELECT
    r.OrderId,
    r.ReceiptId,
    r.Kind,
    r.State,
    r.RefusalReason,
    r.FiscalChannel,
    r.Amount,
    r.Currency,
    r.EndedAt
FROM receipts.Receipts r
WHERE r.State IN (N'Refused', N'Abandoned')
ORDER BY r.EndedAt DESC;
```

- **One row, or one `RefusalReason` on a few orders**: something about those
  orders, ordinarily a tax category the connector has no code for, or a refund
  by amount at an operator that takes lines alone.
- **Every receipt `Refused` for one reason since some hour**: the seller's own
  details, or a change at the operator. Compare `Fiscal:SellerTaxId` and
  `Fiscal:SellerName` with what the operator has registered.
- **`payments-on-two-fiscal-channels` or `refund-line-not-packed`**: Receipts'
  own reasons, and no channel was asked
  ([ADR-363](../backend-architecture/adr/ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)).
  Many of the first since a change of `Fiscal:ByPaymentChannel` is that map.
- **Many `Abandoned` with one `FiscalChannel`**: a deployment may have several.
  A name that is no longer under `Fiscal:Channels` is asked by nobody, and
  Receipts' log says so. Put it back.
- **Many `Abandoned`**: the channel was down, or refused the key, for the whole
  age. `receipt-overdue.md` was the earlier warning of it, and
  [its page](receipt-overdue.md) tells the causes apart. Mend that first, or a
  second try ends as the first did.

How the channel is answering now:

```promql
sum by (outcome) (rate(receipts_fiscal_duration_seconds_count[10m]))
```

`unavailable` alone says it still gives no answer.

## Fix it

Each failed receipt also raised a `receipt_failed` review of its order, unless
that order had one open. [`order-review.md`](order-review.md), *`receipt_failed`*,
is the procedure for one: finding the cause, having Receipts ask again, and
recording a receipt that was issued by hand. **Its step 4 takes a list of ids as
well as one**, which is the way back from an outage: take every `Abandoned` row
of the query above, and delete the reviews of their orders.

Before that, ask whoever runs the channel whether it issued any of them. An
answer can be lost after the operator has acted; the key is the same on the
second try, so asking again issues nothing twice.

## Closing it

The alert clears an hour after the last receipt failed, **whether or not any was
settled**. Close it on the table: the first query returns no row.
