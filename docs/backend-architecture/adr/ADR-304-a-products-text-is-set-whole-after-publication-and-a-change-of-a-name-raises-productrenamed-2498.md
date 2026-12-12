# ADR-304 — A product's text is set whole after publication, and a change of a name raises ProductRenamed (#2498), amending ADR-026, ADR-075, ADR-090, ADR-284, ADR-293, ADR-298 and ADR-300

**Decision.** A seller sets a product's text through
`PUT /v1/catalog/products/{id}/text`, `SetTextCommand`, behind `catalog:write`
and
[ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)'s
ownership check and keyed under
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md):
the name, the description and the localisations, each whole and each held to
publication's rules
([ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)).
A null description clears it, an empty list removes every localisation, and an
omitted list is a 400. A held locale keeps its row and takes the new text in
place. A draft's, a published product's and a bound product's text are set
alike, since the name stays the seller's
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
On a published product a change of the name or of any localised name raises
`ProductRenamed`, Catalog's version 1 contract carrying `Name` and `Names`
whole, stamped as
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
stamps a product's events; and any change of its text raises
`ProductTextChangedDomainEvent`, which no contract maps, so its `Local` row
drops the cached page through `ProductTextCacheInvalidator`. A description
alone raises only the second, and a draft neither, since its publication
carries the names. The set locks the product's row before it loads the
product, as
[ADR-300](ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)'s
gallery set does, since a change of a localisation alone touches only its own
rows.
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
run stages `ProductRenamed` with the names a product has now, on the price
change's terms: for each published product not withdrawn that has raised a
later event since its publication, at `LastEventAt`.
**Why.** ADR-284 fixed a product's text at publication until a command and an
event carrying the names whole arrived, because the BFF stores a product's name
to resolve an order line long after the product changes. The names are sent
whole rather than as a difference, so a repeat changes nothing and the stamp
orders two changes, as `ProductIdentifiersChanged` is. A description is still
Catalog's own reads' to serve, so a change of it alone publishes nothing: a
message carrying only what no subscriber stores is the member ADR-284 refuses,
made a whole message. The cache's event is its own, so that one handler drops
the page whatever changed.
**Consequences.** No consumer binds `ProductRenamed` yet, so this release
publishes ahead of its first consumer, as ADR-283's event did, which
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order now admits for a type no release binds, its note naming the case. The
BFF's name projection takes it in #2626, on
an endpoint no earlier release listens on, and until then the broker drops it,
so an order line shows the name a product had at publication; a republish after
that consumer binds fills in what was dropped. The republish stages a
`ProductRenamed` for a product only ever repriced too, since `LastEventAt` does
not say which event it stamped, and the names it carries are the product's
own. The listing, which is uncached, shows a new name at once, and the cached
page once its `Local` row is delivered. The lock is held for the set's short
transaction, so another write to that product waits on it.

**Amended by
[ADR-308](ADR-308-a-text-sets-lock-rests-on-a-change-that-can-touch-only-localisation-rows-2639-amending-adr-304.md)**:
a change of a localisation alone *can* touch only its own rows, so the
decision's sentence on the lock above reads that way; a published product's
change of a localised name moves the product's row too.

**Amended by
[ADR-333](ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md)**:
`ProductRenamed` has a second consumer, Ordering, which keeps the product's
own name.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
