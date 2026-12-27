# ADR-411 — A packing names the supplements paid for its order, and a sale receipt waits for the capture of each (#3114), amending ADR-354 and ADR-399

**Decision.** `OrderPacked` carries `SupplementSequences`: the sequence of each
supplement whose proposal was accepted and applied, in order, and an empty list
where the order had its first payment alone. A proposal that closed unpaid, or
was withdrawn, is not named, whatever its payment did.

Receipts keeps the list with the order, and with each capture the sequence of
its payment. No sale receipt is due until the first payment and every
supplement named has a capture. The conditions of
[ADR-354](ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)
and
[ADR-399](ADR-399-a-capture-says-how-much-of-it-goes-back-at-once-and-a-sale-receipt-waits-for-it-3074-amending-adr-354.md)
then decide as they did.
**Why.** ADR-399 left two courses in which the sale falls due on the first
capture alone: the difference is returned later than the capture is published,
or the amendment comes after a payment taken in one step. An order of 90 is
captured at 90, has 20 returned and has a supplement of 20 captured. The
receipts came to 70 where 90 was kept. No amount in those events tells the first
capture from the last, and which payments an order has is Ordering's to say. The
packing is where it can say so for good, since no amendment follows it
([ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)).

A count of payments was rejected. A supplement taken in one step may be captured
before its proposal closes unpaid, and that capture would stand in the count for
one still to come. An event of Payments' own, saying the last capture is in,
stays rejected for ADR-399's reason.
**Consequences.** Without the member the rule is ADR-399's, so neither service
has to be deployed first, and an order packed by the release before can still
get the receipts it got then. A capture Receipts kept without its sequence
stands in for one payment, whichever it was.

A named supplement whose capture fails for good leaves the sale waiting. It did
so before wherever the other payments did not come to the total. The wait is new
where they do: the order came down again after the supplement, or the first
capture alone was the total, as in the two courses above. Ordering's
`capture_failed` review tells a person, who has the receipt for what was kept
issued by hand.

A supplement of which nothing is owed any more still ends the wait. It is
captured at zero, or whole on a channel that takes no part of a hold, and the
sale then waits for the refund as ADR-399 has it. One due on delivery is
captured by its channel's report alone, as any collection is.

A supplement the packing does not name can still be captured after the sale
receipt, and its refund then gets a receipt the capture has none for: that is as
it was.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
