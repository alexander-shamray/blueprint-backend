# ADR-326 — A payment on delivery is never due above the amount it was opened for, as an amendment is bounded by the amount held (#2695), amending ADR-315 and ADR-323

**Decision.** A collection on delivery keeps the amount the payment was
opened for as its bound, and what is due stays the record's amended total
within it
([ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md));
neither is raised to the record's authorisation amount. A channel that does
not hold opens the payment for the placed total
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)),
`PaymentAuthorised` carries that amount, `ConfirmOrder` records it as the
order's `HeldAmount`, and `Order.Amend` refuses a total above it
([ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)),
so no amendment of an order paid on delivery passes the amount opened for and
Payments never records one that does. An amendment whose total a line packed
within its bound takes above the placed total is refused in Ordering and
waits for the supplement
[the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md)
gives it (sections 5.6b and 5.7a). This amends ADR-323's consequence and the
note it left on ADR-315: an order amended above the amount opened for is not
one a payment on delivery meets, rather than one due only that amount.
**Why.** #2695 proposed bounding a collection by the record's authorisation
amount or its amended total, reading ADR-323 as leaving an order amended
above its placed total collectable only in part. That order is refused before
Payments is told of it, so the change would only widen the bound past what
the customer agreed to pay at the door: a report above the placed total would
be captured and logged instead of being a mismatch, for money nobody owes.
Raising the amount held on such a channel to the authorisation amount, so
that the amendment would go through, was rejected too: the design makes a
one-step channel's excess a proposal with a supplement, with nothing special
configured for it (section 5.7), and the change would move Ordering, the saga
and Payments' event to undo, for one channel, the rule that the amount held is
what Payments opened.
**Consequences.** On an order paid on delivery, an overweight line that takes
the total above the amount opened for is refused, as on a channel that charges
in one step, until the supplement lands, and ADR-319's acknowledgement is all
its sender is told; now that a product may carry a tolerance
([ADR-316](ADR-316-the-bffs-quote-returns-the-authorisation-amount-and-a-product-may-be-published-with-a-quantity-tolerance-2487.md)),
that refusal can be met. Payments' bound rests on
Ordering's: a record amended above the amount opened for, which only an
Ordering without ADR-319's check could send, would still have a collection
of that total read as a mismatch for a person. Nothing in the code changes;
`OrderAmendmentTests` pins the refusal and `OpenPaymentHandlerTests` the
opening at the total, the two ends this rests on.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
