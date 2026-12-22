# ADR-360 — The packer's product search matches a barcode whole, from the set Ordering keeps of each product (#2523), amending ADR-333

**Decision.** `GET /v1/packing/products?query=` also finds a product one of
whose barcodes is the query, less the spaces around it, compared character for
character and never in part. What it finds is still only what an order could be
placed for. `ProductBarcodeProjection` keeps each product's barcodes in
`ordering.ProductBarcodes`, from Catalog's `ProductPublished` and
`ProductIdentifiersChanged`. Each states the whole set and the newer
`OccurredAt` replaces it, under a stamp in `ordering.ProductBarcodeStamps`.
`ProductIdentifiersChanged` binds `ordering-product-identifiers`, an endpoint
no earlier release listens on. A publication that has no `Barcodes` member
writes nothing. A code that is blank or wider than its column is dropped and
logged.
**Why.** This amends
[ADR-333](ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md),
whose search matches a product's name, which someone holding a scanner has no
reason to type
([the ERP exchange design](../../superpowers/specs/2026-12-08-erp-exchange-design.md),
section 5.6). The query's one parameter serves both, since the client need not
know which a scanner sent, and a name that holds the digits of a barcode is a
match worth showing. A barcode matched in part would find the wrong product
without a word. The stamp has a table of its own because a set may be empty, and
no row of it could then refuse an older one; the barcodes have rows rather than
a list in one column so that each product of a search costs one seek. The queue
is new for the reason
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)
gives a late consumer: a replica of the release before would skip the event on
a queue it reads.
**Consequences.** A product identified before this release is not found by its
barcode until its identifiers change or Catalog republishes
([ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
so the republish is a step of this rollout, run once no replica of the release
before is left to take its publications. Two products may answer to one barcode,
as two sellers' may, and the packer chooses. A scan reads the whole name index,
as a search whose words few names hold does. The external identifier the same
events carry is not kept, since no packer reads it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
