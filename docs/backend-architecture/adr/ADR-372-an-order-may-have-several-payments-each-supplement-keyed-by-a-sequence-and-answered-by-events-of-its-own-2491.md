# ADR-372 — An order may have several payments, each supplement keyed by a sequence and answered by events of its own (#2491), amending ADR-235, ADR-257, ADR-258, ADR-271, ADR-322 and ADR-335

**Decision.** A payment is keyed by its order and a sequence. Zero is the
order's first payment, which every row before this is, and each supplement
takes the next number, which Ordering gives it. Refunds name the sequence too.

1. **The supplement.** `OrderAmendmentAccepted` may carry `SupplementAmount` and
   `SupplementSequence`, and Payments keeps both in
   `payments.PaymentSupplements`. `AuthoriseSupplementaryPayment` asks for the
   payment by order, sequence, amount and currency, with no subject
   ([ADR-028](ADR-028-a-money-movement-command-carries-no-subject.md)). Its
   amount is compared with the acceptance's; one with no acceptance yet waits,
   as an authorisation with no `OrderPlaced` does. The payment then runs as any
   other, a step of the customer's included.
2. **The verdict** is `SupplementaryPaymentAuthorised` or
   `SupplementaryPaymentDeclined`, never the first payment's events. Every other
   payment event carries an optional `Sequence`, absent for the first payment,
   but for `PaymentReportedAfterCancellation`, whose reference names the payment
   to the person who reads it.
3. **The end.** `OrderAmendmentClosed` may name the supplement. Payments then
   ends that payment as a cancellation would, with the reason
   `proposal_closed`, and leaves the order's others. An authorisation after it
   is declined. Money reported after it is a `PaymentReportedAfterCancellation`,
   and so a `payment_after_cancellation` review of an order that goes on, and
   goes back as a late payment's does
   ([ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).
4. **The whole order.** A supplement is part of the total once the
   `OrderAmended` it paid for names it, in `SupplementSequence`. A despatch
   captures every payment that is: each supplement in full and the first for the
   rest. One before that takes the total from the first alone and leaves the
   supplement held for its proposal's end. An amendment delivered once the first
   payment is captured, or its capture refused for good, has its supplement
   captured then, for no more than the order still owes. An amendment after the
   captures refunds from the newest payment back. A cancellation ends every
   payment. Each is a unit of work of its own, and a redelivery finishes what a
   fault left.
5. **One payment by name.** `CapturePayment` takes its amount from the first
   payment alone. `RefundPayment` and the operator's refund name a sequence, as
   does the action read, `GET /v1/payments/{orderId}/action?sequence=`; without
   one each means the first. The operator's read lists every payment.

A provider is asked under `{order}-{sequence}` where it was asked under the
order, and the first payment keeps the keys it had. A payment due on delivery
takes the same text as its reference. The two events of a proposal arrive on
`payments-amendment-events`, a queue no earlier release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
**Why.**
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)
refuses a proposal above the amount held because an order had one payment, and
the provider protocol has no way to raise a hold. A second payment asks nothing
of it that a first does not, so a channel that takes the money in one step has a
supplement refunded and declined as its first payment is
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)).
The verdict has contracts of its own because the saga, Notifications and the BFF
read `PaymentAuthorised` and `PaymentDeclined` as facts about the order: a
declined supplement would cancel an order that is paid for. A capture and a
refund keep their contracts, since money taken or returned means the same
whichever payment it is.

The sequence is Ordering's, because one order takes one proposal at a time and
its number has to be known before Payments has heard of it. Supplements are
taken in full and the first payment cut, because the first hold is the one that
has a margin; below the supplements' own sum the newest gives way first, which
is the order the refunds go in. The ids of a supplement's own refunds are an
HMAC under its secret and not a mask of the order's id, as
[ADR-325](ADR-325-an-amendments-refund-id-is-an-hmac-of-its-revision-under-a-key-each-payment-draws-2693.md)
has it for an amendment's: a mask holds no sequence, and nobody can take an id
they cannot work out. Its void's row draws a random one, since the order's own
id is the first payment's void. A share before the amendment would lose the shop
money: a despatch closes the proposal, and what the supplement had taken of the
order as it was would go back. A part a provider refused to return is not taken
from another payment instead, because it is already with a person.
**Consequences.** Nothing sends the command yet. Ordering still refuses a
proposal above the amount held, and lifts that in a later release
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)):
a Payments replica of the release before finds a payment by its order alone, and
would find two. A capture that fails for one payment leaves the others taken, so
an order may be paid in part, which its `capture_failed` review does not say;
the operator's read does. Payments records no despatch and reads the first
payment for one, so a supplement can be captured before the despatch where a
`CapturePayment` took the first payment early. A first payment due on delivery
says nothing of a despatch: a supplement held beside it, which takes a
deployment that changed its default channel between the two, stays held when its
amendment is delivered after the despatch, and only the operator's read shows
it. A despatch handled between a later amendment and the one that names the
supplement can find a total above the first hold: it is refused as
`payment.capture.above_authorised` and takes nothing, nor does the late
amendment, so the error it logged and the operator's read are what show it. The
BFF keeps an order's first capture alone, which no route returns. Two
payments are two entries on a customer's statement, and two
provider fees. The migration down deletes the supplements, their refunds and the
lines of those, since the key before has no room for them, so money held by one
is then known at the provider alone.

**Amended by
[ADR-373](ADR-373-payments-records-the-despatch-and-an-amendment-after-it-has-its-supplement-captured-2873.md)**:
Payments records the despatch, and a supplement applied after it is captured by
that record and not by what became of the first payment. A `CapturePayment`
before the despatch no longer has a supplement taken early, and the two cases
above that left one held, a first payment due on delivery and a despatch refused
as above the first hold, are captured when the amendment arrives.

**Amended by
[ADR-379](ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)**:
Ordering sends the command where its setting is on, and
`OrderAmendmentAccepted` says how long it waits for the verdict.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
a supplement taken in one step is authorised and captured, not refunded and
declined. It may so be captured before it is part of the total, and an amendment
handled then leaves it out.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: a
sequence below zero is a later attempt at the first payment, asked for under `{order}-a{attempt}`. Without a sequence, a
refund, a capture and the action read mean the live attempt, and the operator's read lists the others as
`EarlierAttempts`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
