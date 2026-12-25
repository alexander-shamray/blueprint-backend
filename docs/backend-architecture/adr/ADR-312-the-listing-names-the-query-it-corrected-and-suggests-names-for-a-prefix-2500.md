# ADR-312 — The product listing's reply names the query it corrected, and a suggestions route completes a prefix from the search index (#2500), amending ADR-306

**Decision.** `GET /v1/catalog/products` answers with `ProductListPage`:
`CursorPage<T>`'s `Items` and `NextCursor`, then `CorrectedQuery`, which is
null for a page with no `q`, for a search that matched nothing, and for one
whose reading as typed matched with every word beginning a matched product's
word with no edit. Otherwise it names the reading
[ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)
matched with the fewest edits, the earlier reading on a tie: each of its
words as typed, in lower case, where it took no edit, and otherwise the word
a matched product holds that it is closest to — fewest edits, then the word
more products hold, then the ordinal least — written as the names that hold
it most often write it. `ProductSearchIndex.Find` returns it beside the
matches as `ProductSearchResult`, computed from the whole match before a
category narrows it, and every page of one query names it alike; the page's
rows are still every reading's matches, as ADR-306 makes them.
`GET /v1/catalog/products/suggestions` takes `q` and `limit` and answers with
`ProductSuggestionsDto`, whose `Names` are the names of the listed products
the search matches, a name only where every word of a reading begins one of
its own words, ordered by the edits that takes, then by the name compared
ordinally ignoring case, then as written, one per name whatever its case,
and at most `limit` of them, clamped to
`GetProductSuggestionsHandler.MaxLimit` and that ceiling when omitted. It is
`GetProductSuggestionsQuery`, anonymous on §10.2's `catalog-public` route as
the listing is, a blank `q` suggests nothing and a `q` past
`GetProductsValidator.MaxSearchLength` is a field-keyed 400. Beyond the
read of what changed since the replica's last read, which every search
makes, no statement reads rows for its answer, which is the index's alone: a
ranked list cut at its ceiling, with no cursor, §6.5's third exception to
pagination.
**Why.** #2500 asked for both, and the owner took them on 2026-12-10 as the
rest of the in-memory search chosen on 2026-12-08. A shopper whose typo or
wrong layout found something should be told what was searched for, and
`SearchText`'s folded spelling, `moloko` for `молоко` and `valnut` for
`walnut`, is no word anyone wrote, so the index keeps each name's words as
written beside the spelling it matches on. A suggestion completes what is
being typed, one request a keystroke, so it reads only the index; a cursor
would page a ranking nobody reads past its first few names, and the ceiling
is what bounds the list. Ordinal comparisons and the ties above make every
replica answer one query alike, as
[ADR-309](ADR-309-a-searched-listing-page-is-cut-in-the-search-indexs-memory-2637.md)
argues for the searched page's order.
**Consequences.** Each replica holds every listed product's names and each
name's words as written, beside the words it matched on before, so its
memory grows with the catalogue's text. A correction is in lower case, a
word it changed is in the names' spelling, not the shopper's, a word
repeated or past `ProductSearchIndex.MaxWords` is left out of it, and a page
of the union of readings can hold rows the named reading did not match; a
category's page may name a correction and hold no row. A word typed in the
other layout is named as that layout spells it, so a doubled letter the
folding ignored stays doubled. A suggestion, like a search, may name a
product deleted by hand until the replica restarts, and costs the replica a
match on every request, which the request's deadline and the gateway's
anonymous budget bound as they bound the listing's
([ADR-220](ADR-220-the-anonymous-product-searchs-whole-table-read-is-bounded-by-the-gateways-anonymous-rate-limit-2215-amending-adr-073.md)).
The listing's reply is no longer `CursorPage<T>` itself but opens with its
two members, so a client reading those reads it unchanged. This amends
ADR-306, which left both parts to this record.

**Amended by
[ADR-392](ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)**:
the index holds a bounded number of each product's words, so a suggestion or a
correction reads only those, and none reads a product an operator suspended.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
