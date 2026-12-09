# ADR-292 — A product has a status, and a draft is in no public read, no price quote and no republish (#2521), amending ADR-090 and ADR-179

**Decision.** `Product` gains `Status`, a `ProductStatus` that is `Draft` or
`Published`, stored by name in `catalog.Products.Status` with `Published` as
its default, so every row older than the column and every insert of the
release still running beside this one is a published product. A withdrawal
stays `WithdrawnAt`, since a draft may be withdrawn too and a withdrawn
product keeps whether it was ever published. The public listing, the
one-product read and `GetPrices` leave out a draft as they leave out a
withdrawn product: it is the same 404 as an unknown id, and absent from a
quote ([§6.5](../06-cqrs.md)). A seller's own reads keep it
([ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)).
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
run stages nothing for a draft, withdrawn or not, and a run that names one
exits non-zero as for an id that matches nothing. The public listing's two
indexes include the column, so a page still walks its index with no lookup
([ADR-179](ADR-179-a-listing-orders-index-covers-its-page-and-a-cursors-page-has-its-own-statement-1626.md),
amended); the seller's index does not, since its read keeps a draft.
No member of `ProductStatus` is zero, so EF Core never reads a status as
unset and leaves the column to its default.
**Why.** The ERP exchange design makes a product a draft until a person
publishes it, once it has a price, a name, a unit and a step, and a draft is
visible only to its seller's writers, raises no integration event and is in
no customer read. A quote for a draft would promise an order Ordering then
refuses, since it never heard of the product, and a republish of one would
announce what was never published. A reader that hides a row must be running
before a writer makes one, as
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
orders a consumer before its producer: a draft written while an instance of
the previous release still serves the listing would be shown to every
customer. So the column and its reads land a release ahead of the writers.
**Consequences.** Until the writers land in a later part of #2521, with a
nullable price, a publish step and the seller's draft reads, nothing writes
a draft, and every row is `Published`: the reads pay one more predicate and
the two indexes one more included column for a filter that removes nothing.
A draft written by hand is hidden from the public reads, but the seller's
writes still act on it as on a published product, and a price change would
announce it: the writers bring the checks that refuse that.

**Amended by
[ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)**:
the writers have landed, and a draft's writes raise nothing. The seller's
index now includes the status too, since the seller's read returns it, so
"the seller's index does not" above no longer holds.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
