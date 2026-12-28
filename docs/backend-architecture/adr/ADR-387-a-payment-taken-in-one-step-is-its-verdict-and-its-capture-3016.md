# ADR-387 — A payment taken in one step is its verdict and its capture, whether reported or answered at once (#3016), amending ADR-234, ADR-235, ADR-241, ADR-245, ADR-246, ADR-249, ADR-252, ADR-253, ADR-257, ADR-315 and ADR-372

**Decision.** A provider's word that it took the whole of a `Pending` payment
moves the intent to `Captured` and publishes the verdict the order waits on,
`PaymentAuthorised` or `SupplementaryPaymentAuthorised`, and then
`PaymentCaptured`. It does so by whichever of three courses the word comes: a
`captured` notification, the reconciliation loop's read, and a start answered
`captured`. The first two hold the money to the intent's, and another amount or
currency is a `mismatch`, as for an authorisation. A second report is a
`repeat`. A cancellation afterwards finds a captured payment and refunds it, as
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)
has it.

1. **The read counts what is left.** A capture the provider shows refunded, in
   whole or in part, by anything but a refund that failed, is compared less that
   refund, so money already returned does not pay for an order.
2. **A capture after a decline is a `conflict`**, logged as an error, where it
   was `unapplied` and silent. `unapplied` is left to an `Unreturned` intent's
   capture and to a refund Payments does not hold.
3. **Nothing enters `Unreturned`.** The status, its settlement and the fault
   `OpenPaymentHandler` raises for it stay for the rows that hold it.
4. **A start for a cancelled payment is as it was**: one answered `captured` is
   refunded at once, as
   [ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
   has it, under the one-step id of
   [ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)
   and with the reason it had, so a retry that crosses two releases is a replay.
5. **A margin charged is for a person.** Where a channel that states
   `holdBeforeCapture` takes an amount above the order's total in one step, the
   order goes ahead and an error names both amounts.
6. **A supplement taken before its amendment is applied is no part of the
   total.** `RecordOrderAmendedHandler` leaves it out of what the payments keep.
   Where a later revision was handled first, the one that applies the supplement
   settles that later total again with it.

**Why.** The protocol admits a channel that charges in one step, and its
conformance suite expects such a channel to report an approved payment as
`captured` and as nothing before it. Payments applied that to nothing, by
notification or by reading, so the money was taken, the order was cancelled at
its payment wait, and nothing returned the money. A payment confirmed that way
had no status and its cancellation no refund when
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)
said such a provider is not usable; both exist now. A start answered `captured`
at once was refunded and declined for the same missing refund, and kept so,
one channel would sell to a customer it asks to approve and refuse one it does
not. Both events are published because each has its own readers: the saga
confirms on the first, and Receipts and the BFF record the money by the second.
The margin is not refunded by the unit that finds it, since a notification's
unit calls no provider, and the three courses should end one way.
**Consequences.** The money is taken before the goods leave, which an adopter
whose law forbids it must not configure such a channel for; the despatch then
finds the payment captured and takes nothing. No reader may take a
`PaymentCaptured` to mean that an order was despatched, or that its
`PaymentAuthorised` was handled first, since the broker orders neither.

An order cancelled while its provider has already charged is voided first, and a
provider that will not void a captured payment faults that unit. The capture's
report, or the loop, then moves the intent to `Captured`, and the cancellation's
redelivery refunds it; one already in the error queue is replayed to the same
end. The saga, while its instance is live, sees an authorisation after the
cancellation and raises its review for a person, though the money is on its way
back; once the instance has finalised, that event faults to the error queue
([§9.6](../09-messaging.md)).

A notification carries no refunds. Money returned in the provider's console
before the capture's notification is applied still pays for the order, as a
console refund of any captured payment is not seen
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
A replica of the release before still leaves a `captured` report `unapplied`,
or refunds and declines a start, until the rollout ends; the loop applies the
first later. An intent an older replica refunded without recording it is found
`Pending`, and a start replayed for it answers `captured` though the money went
back. Only the simulator charges in one step here, for a scripted amount, so no
deployment is known to hold one; an adopter whose channel does stops Payments'
consuming endpoints for the rollout, as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
was made.

An adopter's channel that states it holds and does not is found only by the
error line, one order at a time. `PaymentNeedsAPerson` still matches
`unapplied`, for a worker of the release before.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
a cancelled payment that the read by key finds taken in one step is refunded under the late id. One whose Start answers
`captured` is still refunded under the one-step id.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
