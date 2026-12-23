# ADR-373 — Payments records the despatch, and an amendment after it has its supplement captured whatever became of the first payment (#2873), amending ADR-372

**Decision.** Payments stamps `payments.PaymentOrders.DispatchedAt` when it
handles `ShipmentDispatched`, in a unit of its own that commits before the
capture starts. The first instant is kept however often the event is delivered,
and a despatch handled before the placement writes the row.
An `OrderAmended` that names a supplement asks for a capture that takes nothing
unless that stamp is there. Where it is, the order's payments are taken as the
despatch would take them: each supplement already applied, and the first payment
where it is still held. Neither that capture nor the despatch's own takes more
than the total less what the order's payments already keep, a supplement that is
no part of the total left out. This replaces the sentence of
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)'s
fourth point that read the first payment's own state for the despatch.
**Why.** The first payment is a poor witness. One due on delivery never says
that the goods have left, so a supplement held beside it stayed held. A despatch
refused as `payment.capture.above_authorised` leaves the first payment as it
was, so the late amendment that would have brought the total back under its hold
took nothing. A `CapturePayment` before the despatch made the first payment look
despatched, and a supplement was taken for goods still in the warehouse. Such a
supplement now waits. By the time of the despatch a later amendment, handled
first, may have left the payments keeping the whole total, so what is kept
bounds the despatch as it did the amendment. The bound asks nothing about which
came first: the stamp is Shipping's instant and a capture's is Payments' own, so
the two cannot be put in order. The stamp is committed first so that whichever
of the two events is handled second sees the other, and so that a refused
capture does not lose it.
**Consequences.** An order despatched before this release has no stamp, so a
supplement applied to it later stays held. None exists, since nothing sends
`AuthoriseSupplementaryPayment` yet, and Ordering's half of #2491 must not ship
before every Payments replica runs this one
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)).
Money that an amendment took off a payment and its provider would not return is
still kept, so a supplement captured by the despatch takes that much less, as
one captured by the amendment did. The payments then come to the total, and
whoever has the unreturned part in hand reads what was taken before returning
it. A despatch is one more unit of work. An amendment that names no supplement
still retries no refused capture: a total corrected after such a despatch is a
person's to take, as before. The migration down drops the stamps.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
