# ADR-325 — An amendment's refund id is an HMAC of its revision under a key each payment draws (#2693), amending ADR-322

**Decision.** Each payment intent draws a key when it is opened,
`PaymentIntent.RefundIdKey`, a `Guid.NewGuid()` and so 122 bits from the
platform's cryptographic generator, kept in `PaymentIntents.RefundIdKey`, a
column whose default `NEWID()` draws one for every row older than it and for
an insert that names none. No read model, event or log line carries the key.
`RefundRequest.AmendmentRefundId` takes the key and the revision, and the id
of the refund that returns what an amendment took off a captured total is the
first sixteen bytes of an HMAC-SHA256 of the revision's four little-endian
bytes under that key. This replaces
[ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)'s
fourth mask over the order's id, and with it
`RefundRequest.IsAmendmentRefundOf`: `RefundPayment` refuses the ids
`RefundRequest.OrdersReserving` gives, as
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)
has it, and no amendment's id among them. An amendment's refund whose id a
refund already holds still asks nobody and is logged as an error.
**Why.** The masked id could be worked out by anyone who knew the order's id,
for any revision not yet reached, so an operator refunding another order could
take an amendment's id first and leave that amendment's difference unreturned
until a person acted on the log line; ADR-322 refused the id for its own order
alone, since the revision cannot be read back from it. An HMAC under a key no
caller sees gives each revision an id of its own and the same id on a retried
unit, which is what the mask was for, and no caller can compute one, so there
is no amendment's id left for `RefundPayment` to reserve. A key kept per
payment, rather than one held by the service, needs no secret provisioned in
every environment, and has no rotation that would give an in-flight retry
another id. A table of the ids amendments had issued was rejected: an id is
issued only when its amendment arrives, and the operator's refund can come
before it.
**Consequences.** The key sits in the same database as the refunds it keys, so
it is no defence against someone who can read that database, who could move
money more directly. A unit retried across the deploy that replaces the mask,
an amendment's refund asked under the old id before it and again under the new
one after, is refunded twice; an amendment after capture is already
exceptional
([ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)),
and the window is one redelivery. A refund already asked under a masked id
keeps it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
