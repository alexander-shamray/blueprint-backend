# ADR-179 — A listing order's index covers its page, and a cursor's page has its own statement (#1626)

**Decision.** Catalog's three listing indexes include every column of
`Products` their reads take: `IX_Products_PublishedAt_Id` includes `Name`,
`ThumbnailUrl`, `PriceAmount`, `PriceCurrency` and `WithdrawnAt`;
`IX_Products_Name_Id` the same with `PublishedAt` for `Name`; and
`IX_Products_SellerId_PublishedAt_Id`, the seller's own list's
([ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)),
the same as the first. The migration is `CoverProductListingIndexes`, written
as SQL because `IncludeProperties` cannot name a complex type's columns, so
the model snapshot does not record the include lists. That is an exception
to [§7.4](../07-persistence.md)'s rule that a write-model table's DDL is
generated from its configuration, and §7.4's table states it.
`GetProductsHandler` and `GetOwnProductsHandler` send one statement for a
first page and another for a cursor's page, in each ordering, where each
ordering had one statement with `@After… IS NULL OR` in front of the keyset
predicate. `ProductListingPlanTests` holds both halves on the plan the real
statements compile to. This adds to
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md),
whose walk from the cursor is what both halves restore.
**Why.** The stress run 20261030-190623 on e94c4dc65 read the public listing
as the largest CPU statement at 2000 users: 14 331 runs, 12.7 s of CPU. Its
plan in Query Store scanned the clustered index, all 283 products, and sorted
them for every page. The keyed index held neither the name nor the price, so
walking it cost a lookup a row, and over a few hundred rows the planner
priced that above a scan and a sort; a plan compiled on 2026-10-26, over a
smaller catalogue, had walked the index. Nothing in the statement changed
between the two, only the table's size, so the shape would have flipped again
as the catalogue grew. With the columns included the walk needs no lookup and
wins at any size. The seller's index had the same gap: over 300 products a
tenth of them one seller's, its page scanned the table too, which is why it
is covered with the others. The catch-all predicate was the second half: a
predicate that is true for every row when its parameter is null cannot be a
seek, so a cursor's page walked the index from its end, or from the seller's
newest row, and filtered up to the cursor, reading every earlier page again.
ADR-073 promises a walk from the cursor.
**Consequences.** The three indexes now carry the listings' columns, so a
product write that changes its name, price, thumbnail or withdrawal updates
them as well as the table; products are written rarely beside how often they
are listed. A schema change to an included column must rebuild the indexes
without it first, as `PricingServiceTests` does around its collation change,
and since the snapshot does not know the include lists, an EF-generated
migration that touches these indexes would drop them silently: the plan test
is what fails then. The two handlers hold six statements where they held
three. The first page is not cached: whether the walk is cheap enough is for
[ADR-172](ADR-172-the-stress-runs-generator-may-run-on-a-second-machine-1589-adding-to-adr-170.md)'s
next two-machine run to say, and a cache still needs
[§8.2](../08-caching-redis.md)'s invalidation. `OPTION (RECOMPILE)` was
refused for the cursor's page: it compiles on every call of the busiest
read, where a second statement compiles once.

**Amended by
[ADR-292](ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md)**:
the public listing's two indexes also include `Status`, which their reads
filter on, and the seller's index does not, so it is no longer "the same as
the first". The include lists in force are `AddProductStatus`'s.

**Amended by
[ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)**:
the seller's index includes `Status`, `SuspendedBySource` and
`SuspendedByOperator`, which the seller's read now takes, so the include
lists in force are `AddProductDraftsAndSuspensions`'.

**Amended by
[ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)**:
each ordering gains a covered `(CategoryId, …, Id)` index, so the listing
indexes are five, and the public pair and the category pair include `Unit`,
`NetContentAmount` and `NetContentUnit`, which the listing's row now reads.
The include lists in force are `AddCategories`' for those four and
`AddProductDraftsAndSuspensions`' for the seller's.

**Amended by
[ADR-309](ADR-309-a-searched-listing-page-is-cut-in-the-search-indexs-memory-2637.md)**:
a searched page applies its cursor and its order in memory and reads its rows
by one statement whatever its sort and cursor, so a statement per ordering
and per cursor holds for `GetProductsHandler`'s page with no `q` alone.

**Note, 2026-12-10.** The listing's row reads `QuantityStep` beside `Unit`
([ADR-311](ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)),
so the public pair and the category pair include it, and the include lists in
force for those four are `IncludeQuantityStepInListingIndexes`'.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
