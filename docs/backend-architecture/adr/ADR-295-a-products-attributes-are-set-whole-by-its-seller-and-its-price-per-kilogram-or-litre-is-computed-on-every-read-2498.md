# ADR-295 — A product's attributes are set whole by its seller, and its price per kilogram or litre is computed on every read (#2498), amending ADR-075

**Decision.** `Product` gains four of the card's members
[ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)
leaves to Catalog's reads: `Brand`, on a name's rules up to
`Product.MaxBrandLength`; `Composition`, on a description's rules up to
`Product.MaxCompositionLength`; `NetContent`, what one unit holds, an amount in
one of the four UN/CEFACT Recommendation 20 codes `NetContent` lists, two of
mass and two of volume, within `NetContent.MaxAmount` and
`NetContent.DecimalPlaces`; and `ShelfLifeDays`, the whole days the product
keeps, from one to `Product.MaxShelfLifeDays`, which is not the sale margin
`MinimumRemainingShelfLifeDays` holds. A seller sets all four through `PUT
/v1/catalog/products/{id}/attributes`, `SetAttributesCommand`, each member whole
as the identifiers are, so a null clears one; on a draft as on a published
product, and on a bound product by hand, since no external system owns them. On
a published product a change raises `ProductAttributesChangedDomainEvent`, which
no contract maps, so it stages a `Local` row alone, on which
`ProductAttributesCacheInvalidator` drops the cached page; it carries its
write's clock and leaves `LastEventAt` alone, outside
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)'s
order. `ProductPageDto` carries the unit the product is sold in, the four
members, and `PricePerKilogramOrLitre`, which
`NetContent.PricePerKilogramOrLitre` computes after the cache read from the
price the same response serves. A product sold by mass or volume prices its own
unit through it, and one sold in any other unit is priced over its net content,
or has none where it holds no stated mass or volume. It is rounded to the
currency's exponent
([ADR-067](ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md)), half to
even, as `Money.Of` rounds every price ([§5.3](../05-tactical-ddd.md)). The
seller's own read carries the four members, `PublishProductCommand` none, and
the cached row's key moves to its next version.
**Why.** ADR-284 rules an event out for every one of these, so their change
needs a path to the cache that is not the broker's, and the `Local` lane is the
one [§8.4](../08-caching-redis.md) gives an owner's own invalidation. A
whole-set write is the identifiers' form, and lets a seller clear a member
without a second verb. Computing the price per kilogram or litre after the cache
makes it a function of the price beside it, so the two cannot disagree in one
response, and a release that changes the rule changes every cached page at once.
Codes from Recommendation 20 keep one vocabulary with `UnitsOfMeasure`; the
figure is not called a unit price, since an order line's unit price is the price
of one sale unit
([ADR-268](ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)).
No consumer orders on a local event, and ADR-090's republish restages a price at
`LastEventAt`, so the attribute change moves neither. Publication takes none,
because a draft is how a seller completes a product before it is sold
([ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)),
and the publish command's members are already the most any one write takes.
**Consequences.** The listing's row has no price per kilogram or litre, so a
buyer reads it on a product's page and not in a list until the listing's row is
widened, with its covering indexes, by the change that lists products by
category. A product published directly shows no attributes until a second call
sets them. Nothing compares the shelf life with the sale margin, since each is
set alone, so a margin longer than the shelf life keeps every batch off sale
without a word. An external system's sync cannot set the attributes yet, and the
seeder's products have none. The gallery, the category tree and listing by
category are #2498's still, each its own change on ADR-284's rule.

**Amended by
[ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)**:
the listing's row now carries `PricePerKilogramOrLitre`, computed as the
page's is, so the first consequence above no longer holds; and the category
tree and listing by category are built, so of the last consequence's three
only the gallery is #2498's still.

**Amended by
[ADR-299](ADR-299-a-products-sale-margin-is-shorter-than-its-stated-shelf-life-and-both-writes-refuse-one-that-is-not-2604-amending-adr-295.md)**:
the two writes now refuse a sale margin not shorter than a stated shelf life,
so the consequence that nothing compares them no longer holds.

**Amended by
[ADR-300](ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)**:
the gallery is built, so none of the last consequence's three is #2498's
still.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
