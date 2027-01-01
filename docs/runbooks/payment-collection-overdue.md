# Runbook — a payment due on delivery and never reported on

| | |
|---|---|
| Alert | `PaymentCollectionOverdue`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | At least one payment is still `OnDelivery` `ReconciliationOptions.CollectionOverdueAge` after it was opened, with no refusal reported and its order not cancelled |
| Signal | `payments.collections.overdue`, from `ReconciliationMetrics`, `src/Services/Payments/Payments.Infrastructure/Reconciliation` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**An order was to be paid for at the door, and nobody has said what happened
there.** Its channel reports a collection or a refusal through Payments' signed
ingress, and neither was recorded
([ADR-271](../backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).
Where the money was collected, whoever collected it has it and the platform does
not know: no `PaymentCaptured` was published, and no receipt is due.

**The age counts from the payment's opening, not from the delivery**, which
Payments is not told of
([ADR-281](../backend-architecture/adr/ADR-281-a-payment-on-delivery-nobody-reports-on-is-counted-from-its-opening-and-alerted-on-2533-amending-adr-256-and-adr-271.md)).
So a counted parcel may be late, lost or on its way back, and that is the first
thing to find out. Nothing asks the channel again: Payments' worker has nobody
to ask.

## What is *not* affected

- **Every payment on a channel with a provider.** None is ever `OnDelivery`.
- **A refusal that was reported.** It is not counted here, and has raised a
  `capture_failed` review ([`order-review.md`](order-review.md)).
- **A cancelled order, or a supplement whose proposal closed.** Its payment
  stays `OnDelivery` and is not counted.

## Find the payments

```sql
SELECT
    i.OrderId,
    i.Sequence,
    i.Channel,
    i.Amount,
    i.Currency,
    OpenedAt = i.CreatedAt
FROM payments.PaymentIntents i
LEFT JOIN payments.PaymentOrders o
    ON o.OrderId = i.OrderId
WHERE i.Status = 'OnDelivery'
    AND i.CaptureFailedAt IS NULL
    AND o.CancelledAt IS NULL
    AND NOT EXISTS (
        SELECT 1
        FROM payments.PaymentSupplements s
        WHERE s.OrderId = i.OrderId
            AND s.Sequence = i.Sequence
            AND s.ClosedAt IS NOT NULL)
    AND i.CreatedAt < DATEADD(day, -14, SYSDATETIMEOFFSET())
ORDER BY i.CreatedAt;
```

Run it against the `Payments` database. The fourteen days are the default of
`ReconciliationOptions.CollectionOverdueAge`; where the deployment sets
`Payments:Reconciliation:CollectionOverdueAge`, use that age instead.

## Telling money not reported from a parcel not delivered

Both are a row that stays `OnDelivery`. Read where each parcel is, against the
`Shipping` database:

```sql
SELECT OrderId, Status, TrackingNumber, CreatedAt, TerminalAt
FROM shipping.Shipments
WHERE OrderId = '<OrderId>';
```

| `Status` | What it is | Where next |
|---|---|---|
| `Delivered` | The goods were handed over, so the money was collected or should have been | *Delivered and not reported*, below |
| `Dispatched` | On its way, refused and coming back, lost, or delivered with no scan. The tracking number at the carrier says which | *Fix it*, below |
| `Booked` | The carrier has reported neither a collection nor a delivery. Ordinarily it never left, but a parcel nobody scanned reads the same and may have been delivered and paid for | [`unscanned-shipment.md`](unscanned-shipment.md), and whoever carries the parcels, before anything is cancelled |
| `Pending`, or no row | It was never booked | The order's review: ordinarily `not_despatched`, in [`order-review.md`](order-review.md) |
| `Unfulfillable`, `Voided` or `Abandoned` | Shipping has stopped following it | Whoever carries the parcels, and the order's review in [`order-review.md`](order-review.md) |

**The shape of the list is the hint**: one payment alone is usually one parcel
or one forgotten report, and every delivered order on a channel since some day
is a channel that stopped reporting on that day.

## Delivered and not reported

Read what the channel has said about the order, against `Payments`:

```sql
SELECT n.EventId, n.Kind, n.Amount, n.Currency, n.Outcome, n.ReceivedAt
FROM payments.PaymentNotifications n
WHERE n.OrderId = '<OrderId>'
ORDER BY n.ReceivedAt;
```

The log keeps a row for `NotificationLogOptions.Retention`, so an older report
is no longer in it.

- **No row.** No report arrived, or the ingress refused it, which writes none.
  Read the channel's counts:

  ```promql
  sum by (channel, outcome) (increase(payments_notifications_total[24h]))
  ```

  `refused` is a secret or a clock out of step, and
  [`payment-notifications-refused.md`](payment-notifications-refused.md) fixes
  it. `unknown_reference` is a report whose `reference` is not the payment's:
  the order's id in lower case with its hyphens, and for a supplement a hyphen
  and its `Sequence` after it ([the protocol's page](../protocols/payment-provider.md)).
  It is also one sent on another channel than the payment was opened on. A
  supplement reported under the order's id alone is taken as the first
  payment's, where that one is due on the same channel. For requests under the
  channel `unknown`, and for none at all, read the table in
  [`payment-notifications-missing.md`](payment-notifications-missing.md).
- **A row whose `Outcome` is `mismatch`.** More was reported than was due, or
  another currency, or nothing where something was due.
- **A row whose `Outcome` is `conflict`.** It was reported as `authorised`,
  which says nothing was collected.

## Fix it

**Only the channel's report ends one of these, or the order's cancellation**, so
take the list to whoever runs the channel and have each reported for what
happened.

| What happened | Have the channel report |
|---|---|
| The money was collected | `captured`, with the amount collected, once the cause above is cleared |
| The customer refused, or the parcel came back or was lost | `declined`, which raises a `capture_failed` review to work |
| It is still on its way | Nothing yet. Where deliveries ordinarily take this long, raise `Payments:Reconciliation:CollectionOverdueAge`, which no chart renders until a change adds it to `payments-worker`'s ([ADR-343](../backend-architecture/adr/ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)) |
| It never left, as whoever carries the parcels confirms, and will not | Nothing: cancel the order, as [`order-review.md`](order-review.md) does for `not_despatched` |

- **A report is sent again under a new event id where the log holds the first.**
  An event is applied once, so the same id is taken and changes nothing. One the
  ingress refused left no row and may be sent as it was.
- **Do not sign a report for the channel** to clear the alert. What it says was
  collected is then nobody's word, and a receipt may follow from it.
- **Do not edit the row.** A status written in place raises no event, so no
  other service learns what happened and no review is raised.

## Closing it

The alert clears when no payment is that old and unreported. Run the first query
again and close when it returns no row. **It can go quiet with the money still
unaccounted for**:

- The worker is down, or its read of the database fails, which logs
  *"Overdue-collection gauge read failed"*.
- `Payments:Reconciliation:CollectionOverdueAge` was made longer.
- The order was cancelled after its money had been collected.
- A refusal was reported, and a later visit collected the money unreported.
