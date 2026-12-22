# ADR-333 — Ordering keeps each product's name, and a packer searches the products an order could be placed for (#2489), amending ADR-304 and ADR-330

**Decision.** `ProductNameProjection` keeps each product's own name in
`ordering.Products`, from Catalog's `ProductPublished` and `ProductRenamed`,
under one stamp, `NamedAt`: the newer `OccurredAt` wins whichever event
carries it and whichever arrives first. `ProductRenamed` binds
`ordering-product-names`, an endpoint no earlier release listens on, as
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)
has a late consumer do, and `ordering-svc` reads its fault exchange. A blank
name, or one wider than its column, is dropped and logged, and the price in
the same publication is written. A line of the packing order read carries
`productName`, the name the product has now, or `null` where none has reached
Ordering. `GET /v1/packing/products?query=` is the product search, behind the
packing workspace's own permission
([E.6.16](../appendix-e-reference-domain.md#e616-the-packing-workspace)): a
product is found when its name holds every word of the query, anywhere and in
any order, as the database's collation compares text, and a blank query finds
them all. It finds only what an order could be placed for, a product with an
available price and no suspension, and gives its unit, its step and one price
for each currency it can be ordered in, by name, a cursor page at a time.
**Why.** This amends
[ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md),
whose order read gave a product's id alone, which nobody can pick from a
shelf by, and
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md),
which left a rename to the BFF: a name kept from publication alone would be
the wrong one after the first rename, with nothing failing. The name is held
here rather than asked of Catalog, as the price is
([ADR-002](ADR-002-async-messaging-as-the-default.md)), so that Catalog being down stops
no packing. The search is Ordering's and not Catalog's public listing, which
tolerates a typo and reads a wrong keyboard layout
([ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)),
because what a packer may choose is what this service would price, and the two
may differ while an event is on its way. A contains-match on the words is
enough for someone holding the product, and a second in-memory index is one
more thing to fill and restart. It gives every currency rather than taking
one, because the caller holds the order and its currency already.
**Consequences.** A product published before this release has no name here
until Catalog republishes or renames it
([ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
so its lines read `null` and the search does not find it: the republish is a
step of this rollout, run once no replica of the release before is left to
take its publications. The name is the product's own and no locale's: staff
read the seller's language, and an adopter whose staff do not adds the names
per locale as
[ADR-305](ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)
does. A line shows today's name and not the one it was ordered under, which
the order does not keep. A search whose words few names hold reads the whole
name index before it answers, which the permission and the gateway's rate
limit bound. Nothing yet takes what a packer finds: a replacement or an
addition is
[#2490](https://github.com/alexander-shamray/blueprint-backend/issues/2490)'s.

**Amended by
[ADR-334](ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)**:
the workspace's amendment takes a product the search finds.

**Amended by
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)**:
an order line keeps the name it was priced under. The packing read still shows
today's.

**Amended by
[ADR-360](ADR-360-the-packers-product-search-matches-a-barcode-whole-from-the-set-ordering-keeps-of-each-product-2523.md)**:
the search matches a barcode too, whole.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
