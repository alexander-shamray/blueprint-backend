# ADR-293 — A seller drafts a product and publishes it, either side sets its own suspension, and the republish restages each product's mark (#2521), amending ADR-090, ADR-179, ADR-291 and ADR-292

**Decision.** `POST /v1/catalog/products/drafts` starts a draft that the
caller sells, with a name and a price or none, in the platform's piece; the
writes that set a published product's price, identifiers and margin set a
draft's too and raise nothing, and a draft's currency is not fixed until it
is published. `POST /v1/catalog/products/{id}/publication` publishes a draft
that has a price, once, raising `ProductPublished` stamped at the publication,
which becomes the product's `PublishedAt`; a draft's withdrawal raises
nothing. `catalog.Products`' price columns are nullable, and
`CK_Products_PublishedHasPrice` holds that a published product has a price.
`PUT /v1/catalog/products/{id}/suspensions/source` and
`.../suspensions/operator` each set or lift one of
[ADR-291](ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)'s
flags, `SuspendedBySource` and `SuspendedByOperator`, on a published product
that is not withdrawn: a draft is refused as `product.draft`, and the source's
route on a bound product as
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)'s
`product.owned_by_source`, its source being the external system; and a
product its seller suspended on the source's side is refused a binding, as
`product.source_suspended`, since no route of the seller's could lift the flag
once it was bound. Each change
of the combined answer raises `ProductSuspended` or `ProductResumed` and
records its stamp in `SuspensionChangedAt`, from which
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
run restages a published product's current mark; one never suspended has
none. The seller's own reads carry the status, a draft's missing price and
both flags, and the seller's index includes the three, so its page still
walks the index with no lookup
([ADR-179](ADR-179-a-listing-orders-index-covers-its-page-and-a-cursors-page-has-its-own-statement-1626.md)).
**Why.** [ADR-292](ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md)
put a draft's readers a release ahead; this is the release that writes one.
The ERP exchange design has a person publish a product once it has a price,
and an unbound product's source is the platform's own endpoints, so a seller
must be able to start one without a price and finish it. A draft is unknown
to every consumer, so none of its writes is announced and its publication
carries what it holds then. A route per flag means neither side's request can
name the other's flag, which is what keeps each lifted only by its own side.
**Consequences.** Until a platform operator has a permission of its own, the
operator's route is `catalog:write`'s, so the seller of an unbound product
holds both flags: they are kept apart by route, not by caller, and ADR-291's
"the side that set it" reads as "its side's route". A draft starts
with a name and a price alone, so an image, a description and the names per
locale, all fixed at publication, are the one-step publication's still. While
the previous release runs beside this one, its own reads and writes fail on a
draft with no price, for that draft's seller alone, and its writes to a
draft that has one raise what they raise for a published product, announcing
the draft before its publication, until it is replaced. A
suspended product stays in the public reads and in `GetPrices`' quotes, as
ADR-291 leaves them, and Ordering refuses its order.

**Amended by
[ADR-301](ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)**:
a platform operator has a permission of their own, `catalog:admin`, and the
operator's route takes it with no ownership check, so the first consequence
above no longer holds: the seller of an unbound product holds the source's
flag alone.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
a draft's description and names per locale are set through the text route
before publication as well as after it, so "all fixed at publication" above
holds for the image alone.

**Amended by
[ADR-362](ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)**:
an import sets the source's flag on a draft, whose publication then announces
the suspension after itself; both suspension routes still refuse a draft.

**Amended by
[ADR-392](ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)**:
a product an operator suspended leaves the listing's search and its suggestions,
though not the other public reads or the quotes, and a draft's publication is
refused at its seller's bound.

**Amended by
[ADR-405](ADR-405-a-seller-keeps-a-bounded-number-of-drafts-and-the-search-first-reads-only-what-it-finds-3098.md)**:
a seller at their bound starts no further draft until one is published or
withdrawn.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
