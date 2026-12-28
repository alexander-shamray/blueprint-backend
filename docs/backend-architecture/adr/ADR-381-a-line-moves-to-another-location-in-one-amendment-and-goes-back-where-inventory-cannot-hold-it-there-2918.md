# ADR-381 — A line moves to another location in one amendment, and goes back where Inventory cannot hold it there (#2918), amending ADR-320 and ADR-358

**Decision.** A line of an amendment may name a location beside its quantity,
`LocationId` on `LineQuantity` and `locationId` in the packing workspace, and is
then filled from there. It may be any location, one the order has no line at
included. The line keeps its id, product, price and bound, so this is neither a
replacement nor an addition: no `substitution` refuses it or asks the customer,
it is one revision, and an order whose only line moves is left with that line.
Its quantity is judged as any amended quantity is, and a line that holds
nothing, before the amendment or after it, does not change location. A move
beside something the customer has to agree to waits in the same proposal. The
batches said of a line that moves are dropped.

Inventory moves a held line to the location its order names, whole: it takes the
quantity there as a reservation is taken, at an enabled location that has all of
it free, and gives the old one back. Where it cannot, the line stays held where
it was, its quantity moved there as ADR-320 moves one, and Inventory publishes
`Inventory.V1.StockMoveFailed` with the order, the revision and, for each such
line, the product, the location asked for and the one that holds it. A line
whose sale is settled where it is held, or whose order's sale is settled where
it would go, is not moved either. A product put on at a location Inventory does
not have is held as one that names none is, and is reported in the same way.
A line the reservation holds nothing of, because a shortfall took all of it, has
nothing to give back: it is taken at the location named as ADR-320 takes an
increase, short or not, and only the shortfall is recorded.

Ordering consumes the event on `ordering-stock-moves`, a queue no earlier
release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
and while the order is `Confirmed` puts the line back where it is held, at a
revision of its own that `OrderAmended` publishes. An answer to an earlier
revision than the order's is ignored: every `OrderAmended` carries every line,
so Inventory is asked again at the later one, may hold there what it could not
before, and answers that one where it cannot.
**Why.** A picking service that finds a shelf empty while another place has the
goods had two amendments to send, one taking the line off and one putting the
product back: the first is refused on an order of one line, the second is an
addition the customer may have refused, and neither may name a place the order
is not filled from. The customer gets what they ordered at the price they were
shown, so there is nothing to ask them. This amends
[ADR-358](ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md),
which kept an amendment to the order's own locations because Ordering cannot
tell a real one from any other and Inventory never refuses an amendment. The
second half is what changes: Inventory now answers for a location. A move is
taken whole or not at all, and not as
[ADR-320](ADR-320-a-held-reservation-follows-an-amended-orders-revisions-and-an-increase-the-ledger-cannot-cover-is-kept-as-a-shortfall-2488.md)
takes an increase, because those goods are in the packer's hands and these may
not be: a shortfall kept in silence would leave the order waiting for goods
nobody has, where a refusal lets the sender offer a replacement. Asking
Inventory before the amendment was rejected, since the answer could be stale by
the time the amendment is applied and packing would depend on a call. Putting
the line back is Ordering's and not the sender's, because the order's locations
are what a replacement is taken from and what `OrderPacked` tells the ERP.
**Consequences.** The ledger cannot tell a line a shortfall emptied from one an
amendment put back from zero, whose goods are packed, so a move of the first may
end short with no answer to its sender. Between the amendment and the answer the
order names a place that may not hold it, and an order packed in that time keeps
the name, so the sale is reported there: a sender packs after a move only once
it is sure of the goods, as nothing answers one that succeeded. A line put back
counts among `orders.amendments` as any revision does. A count that is wrong
refuses a move a picker could have made, until the count is corrected. What
ADR-358 says of a product that changes location by leaving one line and
returning on another no longer needs two amendments, and two consumed in the
wrong order now end where the later one says. A sender names a location on a
line only once every replica of Ordering and Inventory runs this release: an
older Ordering ignores the member, and an older Inventory keeps the goods where
they were and says nothing.

**Note, 2026-12-28.** A line put back takes with it what a pending proposal,
open or accepted and waiting for its payment, would add to the order: a
replacement goes where the line it replaces went, and another addition too once
nothing else on the order is filled from its place. Applied as it was proposed,
it would have been taken from a location the order had left.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
