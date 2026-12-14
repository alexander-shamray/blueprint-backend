# ADR-311 — A quantity is a multiple of its product's step, and a product may be published in any listed unit (#2485), amending ADR-045 and ADR-268

**Decision.** An ordered quantity is a positive multiple of its product's
step, and `PlaceOrder` and the BFF's quote each refuse any other line as a 422,
`order.quantity_off_step` and `quote.quantity_off_step`, judging each line on
its own, and refuse a product whose positive price times its merged quantity
rounds to nothing, `order.quantity_below_minor_unit` and
`quote.quantity_below_minor_unit`. `OrderLimits.MaxQuantity` is a decimal that
bounds a product's merged quantity as a number in any unit, and `MinQuantity` is
gone: the smallest quantity is the step, so the validators and Inventory ask
only for one above zero. Ordering keeps each product's unit, step and tolerance
in `ordering.ProductUnits`, one row a product, which `ProductPublished` inserts
and nothing updates, and the price reader reads a product with no row as a
piece. An order line stores its unit, and the order events carry it.
`PublishProductValidator` admits any unit `UnitsOfMeasure` lists and any step
`Product.Publish` admits up to `OrderLimits.MaxQuantity`, and still refuses a
tolerance other than zero.
**Why.** [ADR-282](ADR-282-version-2-of-four-contracts-carries-decimal-quantities-and-a-message-is-published-in-one-version-2485.md)'s
release 2 put decimal quantities on the wire, which is what
[ADR-268](ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)
waited for; without a step rule a buyer could order 0.0001 of a chair. The
step is the product's and only the price projection and Catalog's reply hold
it, so the validators cannot judge it, and a well-formed request refused on a
fact of this service's state is a 422 as `order.products_unavailable` is. A
merged line is not judged, because two half pieces would pass as one. A
fraction small enough to round to nothing would be goods for nothing, and an
order of nothing that a payment provider is asked to hold; a product priced
at nothing stays free. The
units are a table and not price columns because a price row is per currency
and only `ProductPublished` carries the three, the reason
[ADR-291](ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)'s
mark is one; a price column would need a guard that let an older publication
write it under a newer price. The join is outer because every product
published before the table was is a piece with no row, and an inner one would
refuse them all until Catalog republished. The line stores the unit because
once a seller can publish kilograms, an order event that said a piece for every
line would be wrong. The step is bounded because past `MaxQuantity` no order
could carry one, and the bound keeps it inside its `decimal(19,3)` column. The
tolerance stays at zero because the amount authorised is still the total: a
packed quantity above the ordered one would cost more than was held.
**Consequences.** A product whose `PriceChanged` overtakes its
`ProductPublished` is orderable as a piece until the publication arrives, and
an order placed in that window stores a piece; the window is a redelivery's.
A unit Catalog lists and Ordering's `UnitsOfMeasure` does not is refused by
the projection, which is ADR-268's release order kept by a failure: the
product is unavailable, but a later `PriceChanged` lists it, and it is then
orderable as a piece until Ordering is released and the publication is
replayed from the error queue. A client that sent a
fraction of a piece now gets a 422 where it got a 400. Selling by weight with a
margin waits on the order storing each line's upper bound and the payment
holding it; until then a weighed product is packed to exactly what was
ordered.

**Amended by
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)**:
a product's row in `ordering.ProductUnits` also holds its tax category, which
a later copy of `ProductPublished` fills where it is empty. Nothing updates
the other three.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
