# ADR-299 — A product's sale margin is shorter than its stated shelf life, and both writes refuse one that is not (#2604), amending ADR-295

**Decision.** Where a product states a `ShelfLifeDays`, its
`MinimumRemainingShelfLifeDays` is less than it. Both writes that can cross the
two hold this: `SetShelfLifeMarginHandler` refuses a margin not shorter than the
stated shelf life, and `SetAttributesHandler` a shelf life not longer than the
set margin, each with the rule failure
`product.margin_not_shorter_than_shelf_life`, and `Product` guards both as bugs
([§5.7](../05-tactical-ddd.md)). A product that states no shelf life takes any
margin within `Product.MaxShelfLifeMarginDays`, and publication, which takes a
margin and no shelf life, is unchanged.
**Why.** A margin as long as the product keeps stops every batch of it from
being sold, and a seller who set the two apart was told nothing
([ADR-295](ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)).
Either write can be the second, so a check on one alone leaves the other order
open. Refusing is preferred to a warning, which no response of these writes
carries, and to clamping the margin, which would change a member the caller did
not write.
**Consequences.** No migration corrects a row that already crosses the two, and
no read reports one. Its seller's next attributes write is refused unless it
clears the shelf life or states one longer than the margin, even where it
changes only another member, until the margin is lowered. A seller who
shortens both writes the margin first, and one who lengthens both writes the
shelf life first.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
