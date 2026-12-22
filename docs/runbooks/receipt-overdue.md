# Runbook — a fiscal receipt nobody has issued in time

| | |
|---|---|
| Alert | `ReceiptOverdue`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | At least one receipt is still `Pending` `FiscalOptions.OverdueAge` after it fell due |
| Signal | `receipts.overdue`, from `ReceiptMetrics`, `src/Services/Receipts/Receipts.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Receipts, with whoever runs the fiscal channel ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**A sale or a refund took place, its receipt is owed, and it is late.** The age
is half of `Fiscal:GiveUpAge`, so on an outage of the fiscal channel this comes
while Receipts is still asking, and mending the channel is enough
([ADR-357](../backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
Past the whole of that age, counted from its first try, a receipt is given up
and [`receipt-failed.md`](receipt-failed.md) is the page.

## What is *not* affected

- **The orders.** The goods and the money are where they should be.
- **Receipts issued since.** One that waits holds back none but the refunds of
  its own order.
- **What is kept.** An order that is owed a receipt is not purged, however old
  its record, so nothing here is lost by waiting.

## Which of three waits it is

Against Receipts' database:

```sql
SELECT
    r.ReceiptId,
    r.OrderId,
    r.Kind,
    r.DueAt,
    r.FirstAskedAt,
    r.Attempts,
    r.NextAttemptAt,
    r.FiscalChannel,
    SaleState = s.State
FROM receipts.Receipts r
LEFT JOIN receipts.Receipts s
    ON s.OrderId = r.OrderId
    AND s.Kind = N'Sale'
WHERE r.State = N'Pending'
    AND r.DueAt < DATEADD(hour, -12, SYSDATETIMEOFFSET())
ORDER BY r.DueAt;
```

The twelve hours are half of `Fiscal:GiveUpAge`'s default; where the deployment
sets another, use half of that.

| The row | What it is | Where next |
|---|---|---|
| `Kind` is `Refund`, and `SaleState` is `Refused` or `Abandoned` | It has to name the sale's receipt, and there is none. **No pass will ever take it** | *A refund behind a failed sale* |
| `Attempts` above zero | The channel is asked and does not answer | *The channel* |
| `FirstAskedAt` is null, `NextAttemptAt` is past, and it is a sale's or `SaleState` is `Issued` | Nobody is asking | *The worker* |

A refund whose `SaleState` is `Pending` is late because its sale is: work the
sale's row.

## A refund behind a failed sale

Settle the sale's receipt, by [`order-review.md`](order-review.md),
*`receipt_failed`*: have Receipts ask for it again, or, where it was issued at
the operator by hand, record that as its step 5 says. The refund's is asked for
within a pass of the sale's row reading `Issued`, and names it.

## The channel

Receipts' log has the reason for each failed try:

```logql
{service_name="Receipts.Api"} |= "was not issued yet"
```

Where the deployment has several channels, the row's `FiscalChannel` says which
is asked.

- **`No fiscal channel named`**: the row was given to one that `Fiscal:Channels`
  no longer has. Put it back; the receipt goes to no other.
- **No connection, a timeout or a 5xx**: the channel, or the operator behind it,
  is down. Whoever runs it has until the age above to bring it back.
- **A 401 or a 403**: the key. Put it right as
  [`docs/secrets.md`](../secrets.md) says.
- **A 202**: the operator has taken the receipt and not issued it yet. Ask it
  why.
- **No connection from one environment alone**: the address in
  `fiscal.baseUrl` or under `fiscal.channels`, or the peer in
  `networkPolicy.fiscal`, in that environment's values.

**Nothing has to be sent again.** Each receipt is asked for at its
`NextAttemptAt`, and the count falls as they are issued.

## The worker

`ReceiptIssuer` runs in Receipts' API host. Look for a pass that fails whole:

```logql
{service_name="Receipts.Api"} |= "Issuing receipts failed"
```

- **The line repeats**: the exception beside it names the cause, ordinarily the
  database.
- **No line, and the pods are up**: too many receipts for the passes, which the
  query above shows as a long list whose oldest `NextAttemptAt` moves. The
  ceiling is the channel's own rate, so agree a higher one with whoever runs it
  before raising `replicaCount`.
- **No pod is ready**: the rollout or the cluster. The host refuses to start
  without its `Fiscal` keys and its retention window, and its first log line
  names the one that is missing.

## Closing it

The alert clears when no receipt is that late. Run the query again and close
when it returns no row. **It can go quiet with a receipt still owed**:

- Each receipt was given up, which [`receipt-failed.md`](receipt-failed.md)
  reports.
- No pod is up to read the table, or the read fails, which logs
  *"Overdue-receipt gauge read failed"*.
- `Fiscal:GiveUpAge` was made longer.
