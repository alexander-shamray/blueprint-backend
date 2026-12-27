# ADR-405 — A seller keeps a bounded number of drafts, and the search index's first read takes only what the search finds (#3098), amending ADR-293, ADR-306, ADR-362 and ADR-392

**Decision.** A seller has at most `Product.MaxDraftsPerSeller` products drafted
and not withdrawn. At that number `DraftProduct` answers `product.drafts_full`,
a rule failure, until one is published or withdrawn, and an import refuses with
the same code each record that would draft a new product, while the records of
products it already knows apply as before. `SqlProductSearch`'s first read, the
one from row version zero, returns only the products the search finds. A later
read still returns one the search no longer finds, so that the index drops it,
but without its name or its localised names.
**Why.**
[ADR-392](ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)
bounded the products a seller lists and left the drafts open, and the first read
fetched every product with every localised name into a list before the index
dropped what it does not hold. One `catalog:write` account could therefore
draft until each replica passed its memory limit at its start, and again at
every restart, with nothing listed. The read alone could be mended, but the rows
would still grow without end, and a later read returns every draft touched since
the one before; the bound alone would still have each start read text it throws
away. Both paths that draft carry the bound, because an import's drafts are the
same rows of the same seller, and a bound on one would leave the other open. A
later read could leave out drafts by their status too, but it would be a second
rule beside the search's own, and an id with no name costs little.
**Consequences.** The bound is the listed one's number, so a seller can fill
their listing once from drafts. An ERP whose unpublished assortment is larger
has its further new products refused, each shown in Exchange's refusals, until
drafts are published or withdrawn or the constant is raised, which is a release.
A seller already past the bound keeps every draft and adds none. A withdrawn
draft is not counted, so a seller who drafts and withdraws still adds rows,
which are never deleted; they cost storage and an id in one later read, and no
memory at a start. The count takes no lock, as ADR-392's does not, so drafts in
flight together may pass the bound by as many as they are, and it is one more
query for each draft and for each new record of an import.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
