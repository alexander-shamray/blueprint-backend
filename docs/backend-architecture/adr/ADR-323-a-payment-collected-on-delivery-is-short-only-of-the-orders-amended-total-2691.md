# ADR-323 — A payment collected on delivery is short only of the order's amended total (#2691), amending ADR-271 and narrowing ADR-322's consequence

**Decision.** A `captured` report for a payment due on delivery is compared
with what is due: the total on Payments' record of the order, as an amendment
leaves it
([ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)),
at the payment's currency exponent and never above the amount the payment was
opened for, or that amount where the order has no record.
`ProviderVerdict.Apply` takes the record's total from the caller, which holds
the order's lock, and `PaymentIntent.Collect` takes what is due beside what
was collected. In
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)'s
table, "the whole amount" is what is due: a collection of it is a capture and
nothing else, one below it is captured with `collected_short`, and one of
nothing at the currency's exponent is a mismatch only where something is due.
The amount opened for stays the bound, so a report for more than it is still a
mismatch. A collection above what is due and within that bound is captured for
what was collected and `applied`, and the notification ingress logs an error
naming the order, what was collected and the amended total.
**Why.** ADR-322 moved the despatch capture to the record's total and left the
payment on delivery comparing with the amount it was opened for, so a customer
who paid an order amended lower, in full, raised a `capture_failed` review
for a shortfall that was never owed. The record is where the total the order
came to is kept, so it is what a collection is measured against.
**Consequences.** Money collected above the amended total is kept until a
person refunds it, as every refund of a payment on delivery is made, and the
error line is all that tells them; the despatch capture returns such a
difference itself, so the two paths do not end alike, and no sale receipt is
due until the refund settles. An order amended above the amount it was opened
for, which a channel that does not hold opens at the placed total
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)),
is due only that amount on delivery, and a collection of the higher total is a
mismatch for a person, so ADR-315's "a payment on delivery collects what is
due then" holds only up to the placed total. The record's currency is not
compared with the payment's, as the despatch capture does not compare it
either. ADR-322's consequence that a lower amended total collected on delivery
reads as collected short no longer holds.

**Amended by
[ADR-326](ADR-326-a-payment-on-delivery-is-never-due-above-the-amount-it-was-opened-for-2695.md)**:
"An order amended above the amount it was opened for ... is due only that
amount on delivery" above names an order that does not occur. Ordering
refuses an amended total above the amount held, which on such a channel is
the amount opened for, so the bound and what is due stay as decided here.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
