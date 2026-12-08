# Payment on delivery as a payment channel — design

Date: 2026-12-08. Status: decided by the owner on 2026-12-08 on issue #2517,
which asks for this design and the code together, with no separate approval.
Frozen at write time; where this document and the blueprint disagree, the
blueprint wins. The decision is recorded as
[ADR-271](../../backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md).

It reopens one recorded non-goal of
[`2026-12-04-payments-acquiring-design.md`](2026-12-04-payments-acquiring-design.md),
*the payments design* below: cash or card on delivery. It speaks of receipts
in the terms of
[`2026-12-04-order-amounts-and-receipts-design.md`](2026-12-04-order-amounts-and-receipts-design.md),
*the receipts design* below, which is not built yet (#2495).

## 1. Intent

A shop that delivers with its own staff takes the money at the door. Every
channel the platform has today takes it before that: a provider holds the
amount when the order is placed, and the despatch captures it. An adopter who
collects on delivery has to fake a provider that approves everything, and then
the platform records a hold nobody has and a capture that did not happen when
the parcel left.

This design makes payment on delivery a kind of channel. The order goes ahead
with nothing held, and the money is recorded when something outside the
platform reports that it was collected. It says what happens when it was not
collected, or not all of it.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. A channel whose payment is confirmed with no hold and captured on an
   outside confirmation, configured like any other channel.
2. A stated outcome for each thing that can happen at the door: paid in full,
   paid short, refused, and paid for an order that was cancelled meanwhile.
3. A refund of money collected on delivery that the platform records without
   claiming to have made it.
4. The order workflow, its saga and its messages unchanged for every other
   channel.

**Non-goals.**

- The customer choosing how to pay at checkout. The payments design leaves it
  out, and so does this: the channel is `Payments:DefaultChannel`.
- The collecting side: a courier's application, a till, a card reader, cash
  that has to be handed in and counted. The platform is told one fact.
- Goods coming back. Nothing in the platform returns a delivered parcel to
  stock, whatever was paid.
- Paying for an order in several collections.
- An alarm for a payment nobody ever reports on (section 8).

**Anti-goals.** Each of these would make the work a failure even if it ran.

- A buyer, or an operator, shown an amount as held that nobody holds.
- Money recorded as collected because a parcel was delivered.
- A fiscal receipt for a sum that was not received.

## 3. Approaches

| Approach | Why it is or is not taken |
|---|---|
| **A connector that speaks the provider protocol and approves every start** | Needs no change here, and lies. The intent reads authorised, the buyer is shown a hold, the despatch asks for a capture, and the connector must answer that the money was taken two days before it was, or decline it and raise a review for every order |
| **A capability flag on the provider protocol**, `holdBeforeCapture: false` plus "capture later" | The adopter still has to run a service whose every other answer is a constant. The protocol would describe a provider that does not exist |
| **A payment method beside the channel**, with its own service and messages | A second owner for "is this order paid", and the saga, the refund lifecycle and the receipts would each have to read both |
| **A kind of channel inside Payments** (taken) | One intent per order as now, one lock, one notification log and one refund lifecycle. The channel's only outside party is whoever reports the collection, and the signed notification ingress already exists for that |

## 4. The channel

`Payments:Channels:<name>:Kind` is `on-delivery`. A channel with a provider
states no kind, so every existing configuration keeps its meaning. A channel
of this kind has a notification secret, which is required, and may have a
previous one during a rotation. It has no address, credential, return address,
description or locale, and the host refuses to start when one is stated: a
channel half one kind and half the other is a mistake in one of them.

A channel keeps its name's meaning. A payment names the channel it was opened
on, so a name whose kind changes under open payments asks the new kind about
the old kind's payments. The adapter faults on such a call instead of
answering it, because an answer would record a provider's hold as released
that the provider still has.

## 5. What happens to a payment

A new status, `OnDelivery`, stands between `Pending` and `Captured`.

1. **Opening.** `AuthorisePayment` opens the intent as now and asks the
   channel to start it. The channel answers at once that the payment is due on
   delivery, and gives the order's id as its reference, which whoever
   delivers the order already has. The intent becomes `OnDelivery`.
2. **The order goes ahead.** `PaymentAuthorised` is published with
   `OnDelivery` set, a new optional member. The saga needs one answer, whether
   the order may go ahead, and this is it. The BFF's projection reads the new
   member and records no authorised amount.
3. **Despatch.** `ShipmentDispatched` captures nothing. A `CapturePayment`
   command is refused with `payment.capture.collected_on_delivery`: an
   amount a sender asks for is not an amount anyone collected.
4. **The report.** The outside confirmation is the notification the platform
   already accepts, `POST /v1/payments/notifications/{channel}`, signed with
   the channel's secret, with the order's id as `reference`. It is
   authenticated, applied once and logged as any channel's is.

`ShipmentDelivered` is not the confirmation. It says the parcel arrived, and a
parcel can arrive unpaid.

## 6. At the door

| What happened | Reported as | The payment | The order | The receipt |
|---|---|---|---|---|
| Paid in full | `captured`, the full amount | `Captured`; `PaymentCaptured` is published | Unchanged | Due, as for any capture |
| Paid short | `captured`, a lower amount | `Captured` for what was collected; `PaymentCaptured` carries that amount, and `PaymentCaptureFailed` follows with `collected_short` | Unchanged, with a `capture_failed` review | None is due by itself (section 7) |
| Refused | `declined`, with a reason or none | Stays `OnDelivery`; `PaymentCaptureFailed` once, with the report's reason or `refused_on_delivery` | Unchanged, with a `capture_failed` review | None: nothing was sold for money |
| Refused, then paid on a second visit | `declined`, then `captured` | As paid in full, or short | The review stands until a person resolves it | Due if paid in full |
| Paid after the order was cancelled | `captured` | `Captured`, and `PaymentReportedAfterCancellation` is published | Stays cancelled, with a `payment_after_cancellation` review | None: there is no sale |

**The order is not moved by any of it.** A shipped order stays shipped. A
message does not bring a parcel back, and what a shop does with an unpaid
parcel depends on where the parcel is: it is left and the debt pursued, taken
back, or brought again tomorrow. The platform tells a person, once, through
the queue it already has for an order whose goods have left and whose money
has not come, and the runbook says what to look at.

**A short payment is a capture and a failure, and neither alone.** Recorded
only as a capture, nobody learns that money is missing. Recorded only as a
failure, the platform denies money it was told about, and that money could not
be refunded. The refundable amount is what was collected.

**A refusal does not end the payment.** The courier may return, or the
customer may pay at the counter, and the later report is applied. A second
refusal adds nothing.

Reports that cannot be true change nothing and are logged under the outcomes
the ingress has: more than was due, another currency, or a collection of zero
for an order that costs something are each a `mismatch`; an `authorised` report is a
`conflict`, as this channel holds nothing. A second `captured` report is a
`repeat`, whatever its amount: one order is collected once, and a balance paid
later is settled by the person who holds the review. Letting a second report
add to the first would turn a sender that repeats itself under a new event id
into money.

**A cancellation before delivery** finds nothing held, so there is nothing to
void and nothing to publish. The payment stays `OnDelivery`, so that a courier
who collected for a parcel already out is heard.

## 7. The receipt

The receipts design makes a sale receipt due when the order is packed and the
sum captured less refunds equals the order's total. That rule already gives the
right answer here, and this design adds no condition to it. It settles what
the rule means at the door, for the builder of #2495.

- **Paid in full**: the collection is the capture, so the receipt is due when
  it is reported and not at despatch.
- **Refused**: nothing was captured, so nothing is due.
- **Paid short**: what was captured is not the total, so no receipt is
  issued by itself. A receipt for the total would record money that was not
  received, and one for the sum collected would record a sale at prices nobody
  agreed to. A person settles which of two things happened. Where the sale
  does not stand, the sum collected is refunded and no receipt is owed. Where
  the shop accepts the lower sum, the order's amounts are what has to change
  first; until an order can be amended after despatch, that receipt is
  issued by hand at the fiscal operator.
- **Paid after cancellation**: the money is refunded and no receipt is owed. A
  jurisdiction that wants a receipt for money taken in error gets it at the
  fiscal operator as well.

## 8. Refunds, and what nobody is told

A refund of money collected on delivery is made by a person. The platform
records that it was asked for, in the refund lifecycle that exists, and the
channel's `refund_succeeded` or `refund_failed` report settles it. The
reconciliation loop asks nobody, since there is nobody to ask. The gauge that
counts refunds accepted and not settled within an age counts these as well,
and that is wanted: a customer is owed money either way.

**Nothing notices a payment that is never reported on.** An order delivered
and neither paid nor refused, as far as the platform was told, stays
`OnDelivery` for good with no alert. A useful age depends on how long the
adopter's deliveries take and starts at a delivery Payments does not consume.
It is left to a change of its own.

## 9. Contracts, persistence and release

- `PaymentAuthorised` gains `OnDelivery`, optional, absent from a message of
  the version before and false there. No other contract changes shape.
- No migration. The status is a new value of an existing column, and the
  reference, the captured amount and the failure reason use the columns there
  are.
- The version before cannot read the new status. A channel of this kind is
  therefore configured only once the release that has it is fully rolled out,
  and that release is not rolled back while a payment holds the status.
- The chart's `paymentProvider.channels` entries take `kind`. The network
  policy opens no port for a channel that dials nobody.

## 10. Testing

- The domain: each transition of section 6, and each that must not happen.
- The verdict table: every report against an `OnDelivery` payment, with the
  order cancelled and not.
- The host with a default channel of this kind, on a real engine: opening,
  despatch, each ending at the door, a cancellation, and a refund settled by
  its report.
- Start refusals: an unknown kind, a provider's key beside the kind, and no
  notification secret.
- The projection: no authorised amount before the collection.
- The chart: the kind rendered, the refusals, and the ports.

## 11. Size

One pull request. The change contract's classes allow the code, the chart, the
chapters and this design together.
