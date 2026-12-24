# ADR-320 — A held reservation follows an amended order's revisions, and an increase the ledger cannot cover is kept as a shortfall (#2488), amending ADR-317, ADR-318 and ADR-319

**Decision.** Inventory consumes `Ordering.V2.OrderAmended` on
`inventory-events`. Its lines are summed by product, since a replacement
will put one product on two lines and a reservation holds a product once,
and `AmendReservationCommand` moves the order's reservation to them. Only a
`Reserved` reservation moves, and only to a revision above
`Reservations.Revision`, which the move then records; a reservation in any
other status, one that does not exist and a revision it has passed are
acknowledged and change nothing. A product the amendment names moves at the
location it is held; one it does not name keeps its quantity; one the
reservation lacks is held where its lowest product, by id, is, unless the
amendment names it at zero, when it holds nothing and gets no line. The ledger's
`MoveAsync`, under each moved product's row lock in product order, gives a
decrease back with no guard and takes an increase from what the location has
free, at most what it asks and never below nothing, whether the location is
enabled or not. A line moved to zero stays on the reservation at zero. What
an increase asks beyond what is free is not taken: the line holds what the
ledger committed, the remainder is written to `ReservationShortfalls` at the
revision, the amendment still applies, and an
`AmendmentShortfallDomainEvent` on the `Local` lane has
`AmendmentShortfallProjection` claim that revision's rows, logging each
product and adding one per line to `inventory.amendment.shortfall`. Each
moved product publishes `StockLevelChanged`; no other event is published.
This amends [ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)'s
consequence for the reservation alone: Payments' authorisation and the
buyer's view still hold the placed figures until their consumers land, and
`owed.txt` keeps their lines. It amends
[ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)
for a product an amendment adds, which goes to that one location and is
never refused, and
[ADR-317](ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md)'s
rule that a disabled location takes no reservation, for a line already held
there and for one an amendment adds there.
**Why.** The goods are already in the packer's hands
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.8), so refusing an amendment the ledger cannot cover would leave
the reservation wrong and fix nothing. Committing the whole increase was
rejected: it would leave a location having committed more than it sells, against
which `SetOnHandAsync` refuses any count below what is committed and
`FulfilAsync` releases more of what is committed than it can draw from the
batches, which it empties, so one wrong count would spread into two statements
that today rely on the opposite. Holding what was free keeps that invariant, and
the shortfall row says by how much the count was wrong. The row, not the
handler, is what the counter claims, because a handler counts once per attempt
and the `Local` lane is at least once and unordered
([§13.3](../13-observability.md)); a column on the reservation could hold only
the last revision's claim and would lose an earlier one claimed after it. The
revision is kept for the reason ADR-319 numbers amendments: a stale one
applied after a later one would undo it, which the inbox cannot see. A
shut location still follows a packed line, since the packer took the goods
from it.
**Consequences.** A reservation's lines can differ from the order's after a
shortfall, and despatch fulfils what the reservation holds, so the shelf's
real count is lower than the ledger's until a stock-take; the counter and
its log line are how that is seen. The shortfall rows are kept with their
reservation, which is never reaped
([ADR-048](ADR-048-a-reservation-row-is-kept-for-as-long-as-its-order.md)).
A line at zero is taken again at zero by a reinstatement, which a location
selling less than it has committed refuses.

**Amended by
[ADR-358](ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)**:
a product an amendment adds is held at the location its line names, and where
the lowest product is only when it names none.

**Amended by
[ADR-381](ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)**:
a product the amendment names at another location moves there whole, or stays
held where it is and is reported.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
