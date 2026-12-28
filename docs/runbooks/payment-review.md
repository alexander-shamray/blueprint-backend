# Runbook — a payment a person must look at

| | |
|---|---|
| Alert | `PaymentNeedsAPerson`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any check in the alert's window that came to `mismatch`, `conflict`, `unapplied` or `unreturned`, by channel and outcome |
| Signal | `payments.reconciliation`, from `ReconciliationMetrics`, `src/Services/Payments/Payments.Infrastructure/Reconciliation` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Payments asked a provider what it holds for a payment, and the answer is one
this service will not apply by itself: **the provider holds money that
Payments has not accounted for**. A customer may have been charged another
amount than their order's, or charged for an order that was never confirmed.
The payment stays as it was, and the loop asks again only at
`ReconciliationOptions.MaxInterval`, because asking again says the same
([ADR-252](../backend-architecture/adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)).

The alert's `outcome` label says which it is:

| `outcome` | What the provider said |
|---|---|
| `mismatch` | It authorised, or took in one step, another amount or currency than the payment's own, or took it and has returned some of it, or shows a refund for other money than the refund's own (ADR-258) |
| `conflict` | A status that contradicts the verdict recorded, or one the protocol does not name |
| `unapplied` | A kind of report nothing applies, which no check meets now that money taken in one step pays for its order ([ADR-387](../backend-architecture/adr/ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)) |
| `unreturned` | Money paid for a payment already ended, by its order's cancellation or by a new price, did not all go back ([ADR-255](../backend-architecture/adr/ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)) |

## What is *not* affected

- **Every other payment on the channel.** The outcome is one payment's, and
  the loop goes on to the next row.
- **The order's own state.** Nothing was applied, so no verdict was
  published and Ordering has been told nothing false. An order still waiting
  for this payment ends at its own timeout.
- **`late`.** Money found for a cancelled payment is reported once, by
  `PaymentReportedAfterCancellation`, and is not counted here. For an attempt
  ended for a new price it publishes nothing
  ([ADR-413](../backend-architecture/adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)).

## Telling it from a notification the ingress recorded

The ingress applies a notification by the same rule the loop applies an
answer by, and records what came of it in `payments.PaymentNotifications`
with the same words. A row there with `Outcome` `mismatch` and no alert here
is the same money seen first by a notification: the payment is still pending,
the loop will ask about it once it is `ReconciliationOptions.PendingAge` old,
and this alert follows. Work it now; do not wait for the second report. A
`mismatch` row for a refund's event is another case: the payment's money
was taken, and the loop asks about a refund still accepted when its check
next falls due.

## Find the payments

The worker logs each one as an error, with the order's id:

```logql
{service_name="Payments.Worker"}
  |~ "which was not applied|found money a person must look at|was not returned in full"
```

Then read the payment and what was reported for it, in the `Payments`
database:

```sql
SELECT
    i.OrderId,
    i.Status,
    i.Channel,
    i.Reference,
    i.Amount,
    i.Currency,
    i.CreatedAt,
    i.NextCheckAt,
    i.CheckAttempts
FROM payments.PaymentIntents i
WHERE i.OrderId = '<OrderId>';

SELECT n.EventId, n.Kind, n.Amount, n.Currency, n.Outcome, n.ReceivedAt
FROM payments.PaymentNotifications n
WHERE n.OrderId = '<OrderId>'
ORDER BY n.ReceivedAt;
```

`GET /v1/payments/{orderId}` on Payments' own host answers the same payment
to a caller holding `PaymentsPermissions.Admin`. Read the provider's side by
`Reference` in its own console: the two must be reconciled by a person
because they disagree.

## Fix it

- **`mismatch`.** The provider's amount is the truth about the customer's
  money. If the order's amount is right, the payment at the provider is to
  be voided or refunded there; if the provider's is, the order is wrong and
  that is Ordering's to answer. Either way it is a customer conversation.
  Money taken in one step counts less what the provider shows returned, so
  a payment somebody refunded in its console is one of these: its order will
  not go ahead on it, and is to be cancelled.
  A refund the provider shows for other money than was asked stays
  `Accepted` here and is asked about again; the provider's console says
  what it really returned.
- **`conflict`.** Read the status the log line names. A verdict recorded one
  way and reported the other is a provider that changed its mind or two
  payments under one reference; the provider's support is the next call.
- **`unapplied`.** A worker older than ADR-387 found money taken in one
  step for a payment still pending. Finish the rollout: the next check
  applies it and the order goes ahead. Return nothing by hand first.
- **`unreturned`.** The refund of money paid after a cancellation was
  declined, failed, or stands with money still held beside it. The order
  has a `payment_after_cancellation` review: follow that section of
  [order-review.md](order-review.md), which names the log line and its
  reasons, and how to record money returned where the provider cannot show
  it. An attempt ended to be priced again has no such review, because its
  order went on ([ADR-413](../backend-architecture/adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)):
  the log line, its reasons and the statement that records the return are the
  same, but the order's next attempt may be waiting for that return, and the
  loop's next check after the statement is what lets it go on.

Payments has one command a person sends, a refund of money a capture took:
`POST /api/v1/payments/{orderId}/refunds`, which
[order-review.md](order-review.md) describes under `refund_failed`
([ADR-258](../backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
Nothing else settles a payment by hand. **Do not edit the row**, but for the
one statement order-review.md gives for money returned where the provider
cannot show it, run whole, since it leaves an ended attempt the check that
says its end: a status written in place raises no event, so Ordering never
learns of it, and the next check finds the same disagreement.

## Closing it

The alert clears when no check in its window has counted the outcome. A
payment that is still pending is asked about again and counted again, so the
alert stays while the disagreement does. **It also clears when the order is
cancelled**, or the attempt ended for a new price: the loop then voids or refunds what the provider holds and
counts what that came to, and only `unreturned` among those is this alert's
([ADR-255](../backend-architecture/adr/ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).
An `unreturned` payment is asked about and counted again until the provider
shows its money back, so its alert stays until then
([ADR-261](../backend-architecture/adr/ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)).
Close on the provider's console showing the payment voided, refunded or
matched, not on the alert. **It goes quiet with the money still held** while
nothing asks, with the worker down or `payments-reconciliation` switched off;
while the checks fault, which is
[`payment-reconciliation-faults.md`](payment-reconciliation-faults.md)'s; and
for good once a last check past the grace finds no payment under the reference,
one still pending, or a status the protocol does not name. An attempt ended
for a new price that has not said its end is the exception: it is asked about
until it has.
