# Runbook — a capture refused for good

| | |
|---|---|
| Alert | `PaymentNotCaptured`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any capture in the alert's window that came to `declined` or `voided`, by channel and outcome |
| Signal | `payments.captures`, from `CaptureMetrics`, `src/Services/Payments/Payments.Application/Intents/CapturePayment` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Payments went to take the money an order had authorised and will not get it.
**Where a despatch asked, the goods have left and the money has not come**
([ADR-257](../backend-architecture/adr/ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)).
Nothing asks again: the provider replays its first answer under the capture's
key, so the refusal is recorded once and counted once.

The alert's `outcome` label says which it is:

| `outcome` | What happened |
|---|---|
| `declined` | The provider refused the capture. An authorisation that expired before the despatch is the usual reason |
| `voided` | No provider was asked: the order's cancellation had released the authorisation, and a capture was asked for after it |

## What is *not* affected

- **The order's own state.** The capture decides none of it: a despatched
  order reads shipped whether or not its money was taken, and the customer is
  told nothing.
- **A capture the provider could not answer.** That is a fault and not a
  refusal: the bus delivers it again, and past its redeliveries it is in an
  error queue, for [`error-queue.md`](error-queue.md).
- **A capture asked for and refused by a rule**, for more than was authorised
  for one. No money was asked for. `command.domain_rejected` counts it for a
  `CapturePayment` ([§13.3](../backend-architecture/13-observability.md)); for a
  despatch it is the error line *"Order … was dispatched and its payment could
  not be captured"*, and nothing counts it.

- **A payment refused or short on delivery.** No capture was asked for, so
  nothing is counted here. Its `capture_failed` review is the signal
  ([ADR-271](../backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).

## Telling one order from a channel

Compare what each channel captured with what it did not, against the `Payments`
database. The counter is no use here: `increase` misses the first count of each
series, which for a refusal is usually the only one.

```sql
SELECT
    i.Channel,
    COUNT(i.CapturedAt) AS Captured,
    COUNT(CASE WHEN i.CaptureFailureReason <> N'authorisation_voided' THEN 1 END) AS Declined,
    COUNT(CASE WHEN i.CaptureFailureReason = N'authorisation_voided' THEN 1 END) AS Voided
FROM payments.PaymentIntents i
WHERE i.CapturedAt > DATEADD(day, -1, SYSDATETIMEOFFSET())
   OR i.CaptureFailedAt > DATEADD(day, -1, SYSDATETIMEOFFSET())
GROUP BY i.Channel;
```

**On a channel collected on delivery read neither count as this alert's**:
`Declined` there is customers who refused or paid short, and a short payment is
counted under `Captured` as well.

One declined beside many captured is one order's authorisation. Several on
one channel are the integration: authorisations expire before the orders leave,
or the channel refuses captures it should take. Work the orders below either
way, and raise a run of them with whoever owns the channel. `voided` is never
the provider's: the capture was asked for after the order's cancellation had
released the hold. Where a despatch asked, a `cancelled_after_confirmation`
review stands beside this one; where a `CapturePayment` asked, no parcel need
have left.

## Find the orders

```sql
SELECT
    i.OrderId,
    i.Status,
    i.Channel,
    i.Reference,
    i.Amount,
    i.Currency,
    i.CaptureFailedAt,
    i.CaptureFailureReason
FROM payments.PaymentIntents i
WHERE i.CaptureFailedAt > DATEADD(day, -1, SYSDATETIMEOFFSET())
ORDER BY i.CaptureFailedAt;
```

Run it against the `Payments` database. **A row that reads `OnDelivery`, or
`Captured` with the reason `collected_short`, is a payment on delivery** and not
this alert's: work it by *Paid on delivery* in
[order-review.md](order-review.md#capture_failed). `Payments.Api` logs each
capture a provider refused as an error, with the reason: *"The capture for order
… of payment … failed"*. **Any other row that reads `Captured` has since been paid**: the
provider reported a capture made at its own console, or the money was collected
on a later visit, and nothing is owed.

## Fix it

Each order has a `capture_failed` review in Ordering. Work it by that section of
[order-review.md](order-review.md): it has the steps for reading the reason,
taking the money another way and closing the row.

- **Do not send `CapturePayment` again.** Payments answers a recorded refusal by
  doing nothing, and the provider would replay it.
- **Do not edit the row.** A status written in place publishes no
  `PaymentCaptured`, so no other service learns of it, and Payments then claims
  money its provider may not have taken.

## Closing it

**The alert clears a window after the last refusal, whether or not anybody was
paid**
([ADR-261](../backend-architecture/adr/ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)).
Close on the reviews: every order the query lists is `Captured` for a reason
other than `collected_short`, or its `capture_failed` review is resolved.
