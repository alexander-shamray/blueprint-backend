# ADR-358 — An order line says where it is filled from, and an amendment's addition is taken from one of those places (#2523), amending ADR-320, ADR-328, ADR-332 and ADR-334

**Decision.** An order line has an optional location, Inventory's id for the
place, which Ordering carries and never reads. `PlaceOrder` may name one on each
item, `OrderPlaced`'s line carries it, and the saga passes it on `ReserveStock`,
so a named line is held there or the reservation fails. A product repeated among
the items names one location or none throughout, or the request is a 400. When
`StockReserved` answers, `Order.ConfirmStock` writes the location of each
`ReservedLine` on the order's line for that product, whether the order named one
or left it to Inventory. A line an amendment creates takes the location of the
line it replaces, and may name no other. An addition that replaces nothing takes
the order's location where its lines have one, and must name one where they have
several; what it names is one of theirs, or the amendment is refused. On an
order whose lines say no location it says none. `AddedLine` and the packing
workspace's `added` carry the member, a proposal keeps it, and the packing order
read shows each line's `locationId`. The lines of `OrderAmended` and
`OrderPacked` carry it, each an optional member of a live contract
([§9.2](../09-messaging.md)). Inventory holds a product an amendment adds at the
location its line names. It moves a product already on the reservation to the
location named only where the reservation holds nothing of it; anything held is
moved where it is. A line at nothing is moved so even where it was settled, and
is settled at its new location only if the order's sale there is.
**Why.** This amends
[ADR-328](ADR-328-a-reservation-line-names-its-location-and-a-sweep-on-one-replica-republishes-a-level-as-a-batch-passes-2497.md),
which gave the reserve command and its answer a location that nothing sent and
nothing kept, and
[ADR-320](ADR-320-a-held-reservation-follows-an-amended-orders-revisions-and-an-increase-the-ledger-cannot-cover-is-kept-as-a-shortfall-2488.md),
under which a new product was held where the reservation's lowest product is:
right for an order filled from one place, and a guess for one filled from two.
The member is the seam for an adopter's sourcing step
([the ERP exchange design](../../superpowers/specs/2026-12-08-erp-exchange-design.md),
section 5.6), which chooses by distance or load, neither of which Ordering
knows. The answer is written over what was asked because the reservation is what
the goods are taken from. An addition is held to the order's own locations
because Ordering cannot tell a real one from any other: each of these came from
Inventory, so the amendment Inventory consumes names no place it lacks, where a
free choice would have added a stock row at one and recorded the whole quantity
as a shortfall, since an amendment is never refused there. It must be
named where there are several because the packer knows which shelf it came from
and a default would be wrong half the time without a word. A held quantity
stays where it is because it can only be given back where it was taken
([ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)).
A line at nothing that
[ADR-332](ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)
settled is the exception to its rule that a settled line never moves: the
figures that settled it are the old location's, and the new one's have not
counted goods taken from it since, so left settled it would sell them again.
**Consequences.** `PlaceOrder` is the customer's own request, so a client may
name any location: one Inventory does not have, or that has not the goods, fails
the reservation and cancels the order as an unavailable product does. An order
confirmed before this release says no location on its lines, and an addition to
it is held as ADR-320 had it. A packer cannot take an addition from a place the
order was not already filled from. A product changes location in two amendments,
one taking it off and a later one putting it back; one that does both is
refused, since what Inventory holds stays where it is. Two that it consumes in
the wrong order, the earlier taking a product off and the later putting it back
from another place, leave it held where it first was, since a revision passed is
not applied. A sourcing step or a picking service names locations only once
every replica of Ordering and Inventory runs this release: an older one ignores
the member, reserves by the default allocation and holds an added product where
ADR-320 says.

**Amended by
[ADR-381](ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)**:
a line may move to any location in one amendment, Inventory says so where it
cannot hold it there, and the line goes back.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
