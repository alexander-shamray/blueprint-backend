# ADR-324 — The BFF's order view takes an amended order's total and lines at its revision (#2488), amending ADR-051 and ADR-319

**Decision.** `Web.Bff` consumes `Ordering.V2.OrderAmended` on
`bff-order-events`, one order at a time as the other order events are
([ADR-177](ADR-177-the-bffs-order-events-run-one-order-at-a-time-in-the-host-1625.md)),
and `OrderProjection` replaces the order's total, with its currency, and
every one of its lines with the amendment's, keeping the revision in
`bff.Orders.Revision`. An amendment at a revision the row has reached or
passed changes nothing. One that arrives before its placement writes a row
with no customer, holding the total, the revision and the lines; the
placement or the confirmation then attributes it and keeps the amended total
and lines, since each fills only what is empty. The lines are numbered by
their position in the amendment, as a placement's are, and a line packed to
zero stays on the order with a quantity of zero, so the detail route shows
each line's quantity as it is now. An amendment names no customer, so an
order already erased is given no row, as with the payment and shipment
events ([ADR-098](ADR-098-the-bff-remembers-the-id-of-an-order-it-erased.md)),
and one whose currency cannot be stored writes nothing, as a payment's does.
The write moves `AsOf`, so the order's event stream tells the client
([ADR-108](ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md)).
This amends [§10.7](../10-api-gateway.md)'s rule that a projection fed by
several streams never overwrites: the total and the lines are now replaced,
and only by a higher revision, a rank Ordering mints, so arrival order still
decides nothing. It amends
[ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)'s
list of the events that feed the projection, and
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)'s
consequence for the buyer's view; `owed.txt` drops the BFF's line.
**Why.** Despatch now captures the amended total
([ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)),
so a view that kept the placed total would show the buyer an amount they were
not charged
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.9). The revision is kept for the reason ADR-319 numbers
amendments: a stale amendment applied after a later one would undo it, which
the inbox cannot see. The amendment carries every line, so the whole set is
replaced rather than each line matched by its id. Keying the lines by line id
was rejected: the table keys them by position, because no line type promised
a product appears once, and no earlier event's line id was kept, so it would
need a migration rekeying every row for a match the whole set does not need.
**Consequences.** The view shows each line's current quantity and not what
was ordered; the ordered quantity, the unit, the authorisation amount and
whether the order is packed, which section 5.9 also lists, are a response
change left to a later pull request under #2488. A row older than the column
reads as never amended.

**Amended by [ADR-415](ADR-415-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
a re-pricing of an order never amended replaces the total and each line's price too, ranked by its attempt.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
