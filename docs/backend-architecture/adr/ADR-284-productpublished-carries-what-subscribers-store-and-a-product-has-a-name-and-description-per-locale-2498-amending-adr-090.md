# ADR-284 — ProductPublished carries only what its subscribers store, and a product has a name and a description per locale (#2498), amending ADR-090

**Decision.** A member joins `ProductPublished` only for a subscriber that
stores it, built or named as the change that will build it; the members it
already carries stand. Of the product card #2498 asks for, that is the name per
locale, because the BFF's projection stores a product's name to resolve an order
line ([E.6.10](../appendix-e-reference-domain.md#e610-the-buyers-order-read)).
Everything else the card holds is Catalog's own reads' to serve, as each member
is built, and rides no event: the description in any locale, the gallery, the
brand, the composition, the net weight or volume, the shelf life, the price per
kilogram or litre, which the server computes from the price and the net content
on read and never stores, and the category. `Product` gains `Description`, the
text a locale with no localisation reads as it reads `Name`, and
`Localisations`: at most `Product.MaxLocalisations` of `ProductLocalisation`,
each a locale, a name on `Name`'s rules and an optional description. A locale is
a BCP 47 tag of a language, an optional script and an optional region, each in
its registry's case, which `LocalisationRules` holds; a product has at most one
localisation per locale. A description is visible text and line feeds, up to
`Product.MaxDescriptionLength`. Both are set at publication and, like the name,
changed by nothing yet. `ProductPublished` gains the optional `Names`, the name
per locale keyed by tag. `GET /v1/catalog/products/{id}` answers with
`ProductPageDto`, the listing's row with the description and every
localisation in locale order, and the seller's own read carries both too; the
caller picks its locale from what it is sent. The cached row's key moves to its
next version, since its shape changed.
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
run puts the names on each `ProductPublished` it stages.
**Why.** An event is a contract every subscriber's release must read, so a
member no subscriber stores is a member nobody can remove and nobody tests
against a consumer. Catalog owns the card and answers for it on read, where a
change needs no message and no replay. A name per locale is the exception
because an order line shows a name long after the product changes, from a store
the BFF keeps, and that store cannot ask Catalog per line. A unit price stored
beside the price is a second figure that one write can leave stale; a read that
computes it cannot disagree with the price it is computed from. One spelling per
locale keeps the key on `(ProductId, Locale)` meaningful, and a variant or
private-use tag is not a language a shop sells in. The read sends every locale
rather than taking one, so a product is one cache entry whatever its readers'
locales, and the client, which knows the buyer's preferences and fallbacks,
chooses.
**Consequences.** The BFF's projection still stores the one `Name` and ignores
`Names` until it stores a name per locale and reads the caller's, which is a
later change of the BFF's own and part of what #2498 still owes; the member is
published a release ahead of that consumer, which
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
allows for an optional member an earlier reader skips. A localisation cannot be
added after publication until a later change gives it a command and an event
carrying the names whole; until then a seller withdraws and publishes again,
which a bound product cannot do, since its external identifier is never taken
again
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
so a bound product's text waits for that change. The listing still shows `Name`
alone, so a buyer in another locale reads the product's own name in a list and
the localised one on its page until `GetProductsQuery` takes a locale. The
detail read is wider than the listing's row, and the cache holds a product's
text in every locale at once.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
a seller sets a product's name, description and localisations after
publication, each whole, so "changed by nothing yet" above no longer holds, and
a change of a name raises `ProductRenamed` carrying the names whole; a bound
product's text is set by hand as an unbound one's is.

**Amended by
[ADR-305](ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)**:
the BFF's projection stores `Names` from `ProductPublished` and
`ProductRenamed` alike, and the buyer's order read takes the caller's locale,
so the consequences' first sentence above no longer holds.

**Amended by
[ADR-377](ADR-377-the-product-listing-and-the-category-tree-are-named-in-the-locale-asked-for-2905.md)**:
the listing takes a `locale` and names each row in it, so a buyer in another
locale no longer reads the product's own name in a list where it has one in
theirs.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
