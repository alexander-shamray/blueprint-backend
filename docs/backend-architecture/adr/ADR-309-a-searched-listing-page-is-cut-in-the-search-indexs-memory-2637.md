# ADR-309 — A searched listing page is ordered and cut in the search index's memory, and its statement reads only that page (#2637), amending ADR-179, ADR-220 and ADR-306

**Decision.** A page of `GET /v1/catalog/products` with a `q` is ordered and
cut in the replica's memory, and SQL Server reads only that page's rows.
`ProductSearchIndex` holds, beside each listed product's words, its listing
keys — the `Name` and `PublishedAt` its page is ordered by and the
`CategoryId` it is narrowed by, together a `ProductMatch` — read in the same
delta as its names, and `IProductSearch` returns the matches with them.
`GetProductsHandler` narrows the matches to the category's subtree, which it
reads from SQL Server first where the query names a category, takes those
after the cursor in the sort's order by a partial sort, and sends the
statement only the first `limit + 1` of them, a batch, each sought on the key
under the listing's own predicates. A batch that comes back short, holding a
product the listing stopped showing after the index read it or a row deleted
by hand, is followed by the next batch from its last match, until a page and
one more row are read or the matches run out. In memory the newest sort is
`PublishedAt` then `Id`, both descending, and the name sort is `Name`
compared ordinally ignoring case, then `Id`, both ascending, each `Id` in
.NET's `Guid` order; a searched page's cursor carries the matched product's
sort key and id, in `ProductCursor`'s form unchanged. So a searched page
reads its rows by one statement whatever its sort and cursor, since its seek
runs in memory, and a page with no `q` stays as
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md),
[ADR-179](ADR-179-a-listing-orders-index-covers-its-page-and-a-cursors-page-has-its-own-statement-1626.md)
and
[ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)
make it.
**Why.** Under
[ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)
a common word sent SQL Server one id per match, which it parsed, sought and
sorted on every page, so one anonymous search cost the database every
replica shares work in proportion to the catalogue
([#2637](https://github.com/alexander-shamray/blueprint-backend/issues/2637)).
Of that issue's three fixes this is the one that bounds the database's share
whatever the search: switching to a walk of an ordering above a match count
still sends or tests every match, and a minimum length leaves a common long
word as costly as before, which is
[ADR-220](ADR-220-the-anonymous-product-searchs-whole-table-read-is-bounded-by-the-gateways-anonymous-rate-limit-2215-amending-adr-073.md)'s
argument against one. An order run in memory cannot be SQL Server's
collation, so it is one that holds alike on every replica: an ordinal
comparison is the same on every runtime, so a cursor minted on one replica
reads alike on another, which a culture's comparison, whose data a runtime
update may move, does not promise.
**Consequences.** A searched page costs SQL Server, beside ADR-306's read of
what changed, one statement of at most `limit + 1` ids per batch and one
more for a category's subtree; what still grows with the matches — matching,
their union and the partial sort — is the replica's own work, in memory. The
request's token reaches it, read before each word's scan and each batch, so
the deadline stops it between those steps as it stops a statement, and the
anonymous budget bounds how often it is asked for. A searched list can order
two rows otherwise than the same list without a search does: by name where
the column's collation and an ordinal comparison disagree, as on a letter
with a diacritic, and in either sort where rows tie on the sort key, since
.NET's `Guid` order is not SQL Server's `uniqueidentifier` order; each list
keeps one order across its own pages, and a cursor minted under the other is
refused. Each replica holds three more fields per listed product, and each
row deleted by hand ahead of a page costs that page one more batch until the
replica restarts. This amends ADR-179, whose statement per ordering and
cursor now holds for a page with no `q` alone, ADR-220, whose short or
common search is no longer the costly one for the database, and ADR-306,
whose statement read every match and sorted them in SQL Server.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
