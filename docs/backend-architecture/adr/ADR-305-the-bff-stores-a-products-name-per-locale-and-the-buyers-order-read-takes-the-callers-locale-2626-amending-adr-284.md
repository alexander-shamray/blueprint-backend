# ADR-305 — The BFF stores a product's name per locale, and the buyer's order read takes the caller's locale (#2626), amending ADR-284

**Decision.** `ProductNameProjection` takes `ProductRenamed` beside
`ProductPublished` and writes each the same way: the name to `bff.Products`
and the names per locale, whole, to `bff.ProductNames`, keyed on
`(ProductId, Locale)`, in one transaction under the `OccurredAt` guard the
upsert already takes, so an older event of either type changes nothing; one
at the row's own stamp writes again, since a republished publication carries
the names a product has now.
`ProductRenamed` binds `bff-product-names`, an endpoint no earlier release
listens on, as
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)
has a late consumer do, and `bff-svc` reads its fault exchange as
[ADR-192](ADR-192-fault-reads-stop-at-consumed-types-1702-amending-adr-190.md)
asks. A name or a locale wider than its column is dropped alone, and a
blank or too-long product name drops the event, as a publication's already
did. The buyer's order routes take an optional `locale` in the query: a line
reads that locale's name, else its language subtag's, else the product's own
`Name`
([E.6.10](../appendix-e-reference-domain.md#e610-the-buyers-order-read)).
**Why.** An order line shows a product's name long after the product
changes, from a store the BFF keeps
([ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)),
so a rename that never reaches it leaves every order showing the name the
product had at publication. Both events carry the names whole and Catalog's
one clock stamps them in its writes' order
([ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)),
so one guard orders them whichever queue delivers first. On the queue an
earlier release also reads, a rename would be skipped by that release's
replicas during the rollout. The order read takes one locale where Catalog's
page sends every one, because its answer is a buyer's own and never cached,
and its lines would otherwise carry each product's every locale.
**Consequences.** `bff.Products.PublishedAt` now holds the stamp of the
newest of a product's events, a rename's included; the column keeps its name
so that the release before reads and writes it unchanged. `tools/bff-replay`
still sends to `bff-order-events` alone, so it replays `ProductPublished` and
never `ProductRenamed`, and its reset keeps both name tables; a rename the
queue missed, one published before this release among them, comes back from
Catalog's republish
([ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)).
A replica of the release before handling a publication writes its name and
no locale's, so that product reads its own name in every locale until a
rename or a republish reaches it, the republish's publication carrying the
stamp the row already holds. The fallback is the tag, then its
language, and no further: a client wanting another order of preference asks
for that locale itself. The customer assistant's order tools read the
product's own name, since they are handed no locale, and the order stream
reads the name once per change of its order, so a rename alone sends it no
event.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
