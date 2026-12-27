# Runbook — a refund accepted and never settled

| | |
|---|---|
| Alert | `PaymentRefundOverdue`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | At least one refund is still `Accepted` `ReconciliationOptions.RefundOverdueAge` after it was recorded |
| Signal | `payments.refunds.overdue`, from `ReconciliationMetrics`, `src/Services/Payments/Payments.Infrastructure/Reconciliation` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**A customer is owed money and nothing here says they got it.** Payments asked
a provider for a refund, the provider took the request, and days later it has
said neither that the money went back nor that it did not. The refund is
`Accepted`, no `PaymentRefunded` has been published, and the order does not
show as refunded.

**A refund may not have been asked for yet.** Payments saves the refund an
amendment, a despatch, a cancellation or a closed supplement owes before it asks
the provider, so a message that ran out of retries leaves the row `Accepted`
with its `AwaitsAnswer` set
([ADR-406](../backend-architecture/adr/ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)).

Payments' worker goes on asking the provider about the payment, with no bound
while its money is held as taken; a cancelled payment's checks can end with the
refund still accepted
([ADR-258](../backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
The alert counts the refunds and not the checks, so it stands whether or not
the worker is asking
([ADR-260](../backend-architecture/adr/ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)).

**A refund of money collected on delivery is asked of no provider**
([ADR-271](../backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).
A person hands it back and the channel reports that they did, so an overdue one
is money not handed back, or a report not sent. Its `NextCheckAt` is null from
the start. Where this page says the provider, read whoever runs that channel.

## What is *not* affected

- **Every other payment.** Each is asked about on its own row; refunds of one
  payment share its check.
- **A refund that failed.** It is settled, is not counted here, and has raised
  a `refund_failed` review ([`order-review.md`](order-review.md)).
- **What the customer was charged.** The refund moves money back; nothing here
  takes any.

## Telling a slow refund from a verdict that was lost

Both are a row that stays `Accepted`. In one the provider has not finished, and
in the other it has and Payments was not told. The provider's own console is
what tells them apart, by the refund's id. **The shape of the list is the
hint**: one refund alone is usually the provider's or a bank's delay, and
several on one channel that were asked for around the same time are usually
verdicts not arriving, so read
[`payment-notifications-missing.md`](payment-notifications-missing.md) and
[`payment-notifications-refused.md`](payment-notifications-refused.md) beside
this page.

## Find the refunds

```sql
SELECT
    r.RefundId,
    r.OrderId,
    r.Amount,
    r.Currency,
    r.Reason,
    RequestedAt = r.VoidedAt,
    i.Channel,
    r.Reference,
    PaymentStatus = i.Status,
    i.NextCheckAt,
    i.CheckAttempts
FROM payments.Refunds r
LEFT JOIN payments.PaymentIntents i
    ON i.OrderId = r.OrderId
    AND i.Sequence = r.Sequence
WHERE r.Status = 'Accepted'
    AND r.VoidedAt < DATEADD(day, -5, SYSDATETIMEOFFSET())
ORDER BY r.VoidedAt;
```

Run it against the `Payments` database. The five days are the default of
`ReconciliationOptions.RefundOverdueAge`; where the deployment sets
`Payments:Reconciliation:RefundOverdueAge`, use that age instead.

`NextCheckAt` says whether anything is still asking:

| `NextCheckAt` | What it is | Where next |
|---|---|---|
| Ahead, by no more than `ReconciliationOptions.MaxInterval` | The worker asks, and the answer does not settle the refund | The worker's lines for that `OrderId`, below, then the provider |
| In the past, and staying there | Nothing is claiming the check: `payments-reconciliation` is switched off ([ADR-113](../backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)) or the worker is not running | Start it again; the refund may settle on the next pass |
| Null | The payment's checks ended and the refund was left behind. Nothing here will ask about it again | The provider: only its notification can settle this one |
| Null, and the refund's `AwaitsAnswer` is 1 | Its provider has not answered, so no check was ever owed for it | *Fix it*, below |

Then read what the checks came to. One that finds the refund still accepted
logs nothing:

```logql
{service_name="Payments.Worker"} |~ "(?i)<OrderId>"
```

The `(?i)` is needed: SQL Server prints the identifier in upper case and the
log line carries it in lower. *"The provider holds the payment for order … as …,
which was not applied: mismatch"* is a refund the provider shows settled for
other money, for [`payment-review.md`](payment-review.md). *"Reconciling the
payment for order … failed"* is a check that never reached an answer, for
[`payment-reconciliation-faults.md`](payment-reconciliation-faults.md).

## Fix it

Read the refund at the provider, by `RefundId` and by the payment's
`Reference`, and take the first row below that fits.

| The provider shows the refund | Do |
|---|---|
| Under this `RefundId` for another amount, and the row's `AwaitsAnswer` is 1 | The provider refuses this one, below |
| Still being made | Take it up with the provider, with the `RefundId`. Tell the customer their refund is late and not lost |
| Made, or failed | Payments was not told, or did not apply what it was told: read its notifications, below |
| Not at all, and the row's `AwaitsAnswer` is 1 | Payments has no answer to it, below |
| Not at all, and the row's `AwaitsAnswer` is 0 | The provider took the request and lost it. Have it report the refund failed; until it does, the refund's amount counts as money on its way and cannot be refunded again here |

Read `AwaitsAnswer` for the refund:

```sql
SELECT r.RefundId, r.AwaitsAnswer
FROM payments.Refunds r
WHERE r.RefundId = '<RefundId>';
```

Where it is 1 the message that asks for the refund is in the
`payments-events_error`, `payments-commands_error` or, for a closed supplement,
`payments-amendment-events_error` queue, and
[`error-queue.md`](error-queue.md) says how to send it again: the refund is
then asked for under the same id, and one the provider did make is only
recorded. Where the message failed with *PaymentMismatchException*, the
provider holds that id for another amount and refuses this one every time. Have
the provider report this refund failed, as a new event for the row's amount,
and then return whatever is still owed as a refund under an id of its own.

Where none of these queues holds the message, an instance of the release before
took it during a rolling deployment and did not ask. The next despatch,
amendment, closed supplement or cancellation of the order asks for the refund. Where none
is due, have the provider report the refund failed and return what is owed, as
above.

For a refund the provider has made or failed, read what it has reported:

```sql
SELECT n.EventId, n.Kind, n.Amount, n.Currency, n.Outcome, n.ReceivedAt
FROM payments.PaymentNotifications n
WHERE n.OrderId = '<OrderId>'
    AND n.Kind IN ('refund_succeeded', 'refund_failed')
ORDER BY n.ReceivedAt;
```

The log names no refund, so match a row to its refund by its `EventId` at the
provider.

- **No row for the refund.** Its notification never arrived, or the ingress
  refused it, which writes no row. Clear a refusal first, by
  [`payment-notifications-refused.md`](payment-notifications-refused.md), or the
  resend is refused as well. Then have the provider send it again: the ingress
  settles the refund from it
  ([ADR-241](../backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
  and the order shows as refunded or raises its `refund_failed` review.
- **A row whose `Outcome` is `unapplied` or `mismatch`.** It arrived and named a
  refund Payments did not hold then, or other money. **Sent again under the
  same event id it is taken and changes nothing**, because an event is applied
  once. Have the provider report the refund as a new event, with the `RefundId`
  and the amount the first query shows; where the money really differs, work it
  as [`payment-review.md`](payment-review.md) does.

Then find why the worker's read did not say so either: a read that leaves the
refund out, or names it by another id, is the channel's adapter to correct.

- **Do not edit the row.** A status written in place raises no event, so the
  customer is not told, the order does not show as refunded, and a failed
  refund raises no review.
- **Do not ask for a second refund to replace one that may still be made.**
  The customer would be paid twice if both are.

## Closing it

The alert clears when no refund is that old and still `Accepted`. Run the query
again and close when it returns no row. **Three things quiet it with the money
still owed**: the worker being down, its read of the database failing, which
logs *"Overdue-refund gauge read failed"*, and a longer
`Payments:Reconciliation:RefundOverdueAge`.
