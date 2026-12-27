# ADR-306 — The product listing's search is an in-memory index in each Catalog replica, tolerant of typos, keyboard layout and transliteration (#2500), amending ADR-073 and ADR-220

**Decision.** `GET /v1/catalog/products` matches `q` through
`IProductSearch`, never by `LIKE`. Each Catalog replica holds a
`ProductSearchIndex` in its own memory: every word of each listed product's
`Name` and of each of its localisations' names
([ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)),
spelled as `SearchText` spells it — lower case, no diacritic, Cyrillic
transliterated to Latin and the spellings a transliteration varies between
folded to one, so `ё` is `е` and `kh` is `h`. A search is read as typed and,
where it holds a letter of either the QWERTY or the ЙЦУКЕН layout, as the
same keys type in the other; a product matches when every word of one
reading begins one of its words within `ProductSearchIndex.Typos` edits —
none for a word under four letters or with a digit in it, one under eight
letters and two from there, a swap of neighbours counting as one.
Punctuation separates words, a search with no word in it finds nothing, and
a reading's words past `ProductSearchIndex.MaxWords` are left unread, since
each word scans every word the index holds. Each search first reads the
products whose row version moved since the replica's last read, the window
closed by `MIN_ACTIVE_ROWVERSION()` and sought on `IX_Products_Version`;
searches arriving together share one read, and
`ProductSearchWarmUp` reads the whole catalogue at start. The page's
statement then reads from the ids found, through `OPENJSON`, a query hint
fixing the join order so each is one seek on the key and only those rows are
sorted, and an empty match answers without reading the table. `q`'s bound,
the sort, the category and the cursor stay as
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)
and
[ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)
decide them. Naming the corrected query in the reply and suggesting names for
a prefix are #2500's later parts, and this record decides neither.
**Why.** A contains-match finds nothing for a typo, a word typed in the wrong
layout or a name written in the other script, which are the commonest ways a
shopper's search goes wrong, and it reads the whole table before answering
the empty page they get. The owner chose the engine on #2500: an index in
Catalog's own memory, rather than SQL Server full-text, which the platform's
image does not carry (ADR-073), or a search service, which is another host
to deploy, feed and keep in step. Reading the delta at each search rather
than on a timer means a search sees every write committed before it began,
but for one a transaction begun earlier and still open defers to a later
search, since the window closes below that transaction's version; so a
seller who renames a product finds it under the new name at their next
search, and an idle replica reads nothing. Every change of a listed
product's name moves its row, through the stamp
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
writes for `ProductRenamed`
([ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)),
a draft's names are read when its publication moves the row, and a product
is withdrawn rather than deleted
([ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)),
so the row version alone says what to read again.
**Consequences.** Each replica holds every listed product's words and reads
the whole catalogue when it starts, so memory and start time grow with the
catalogue, and a searched page is two statements rather than one. A search
that matches many products sends all their ids in one parameter, so a common
word on a large catalogue costs a parameter as large as its matches; the
sort still runs in SQL Server, over those rows. A word is matched from its
start, so text inside a word that `LIKE` found, such as `amp` in `lamp`, is
found only where it is within a typo of a word's start, and the tolerance
finds more than was meant: `lamp` finds `clamp`. The folding is
approximate — `c` and `k` are one letter — and only Cyrillic is
transliterated and only the Russian layout is read, so another script or
layout is matched as typed. A
row deleted by hand stays in an index until the replica restarts, which the
listing's own predicates make harmless, and a database restored to an earlier
point leaves each replica's read ahead of it, so every replica must restart
after a restore. Until a replica's first read has finished — the warm-up's
failed, or a search took the read first — a search makes that read of the
whole catalogue itself, under its own deadline. This amends ADR-073, whose
`q` was a contains-match by `LIKE`, and
[ADR-220](ADR-220-the-anonymous-product-searchs-whole-table-read-is-bounded-by-the-gateways-anonymous-rate-limit-2215-amending-adr-073.md),
whose cheap search is now the costly one: a short or common `q` seeks and
sorts every row it matched, as much as the whole table, which the anonymous
budget and the deadline bound until
[#2637](https://github.com/alexander-shamray/blueprint-backend/issues/2637)
does.

**Amended by
[ADR-309](ADR-309-a-searched-listing-page-is-cut-in-the-search-indexs-memory-2637.md)**:
the index holds each listed product's listing keys too, and a searched
page is ordered and cut in memory, so the statement reads a batch of
`limit + 1` matches rather than every id found, and SQL Server sorts
nothing; a page's statements are no longer two, and ADR-309 counts them.

**Amended by
[ADR-312](ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md)**:
the page names the query it answered where it corrected `q`, and
`GET /v1/catalog/products/suggestions` suggests names for a prefix from the
index alone; this record's two later parts are that record's.

**Amended by
[ADR-386](ADR-386-visible-text-holds-no-unassigned-code-point-and-a-name-the-search-cannot-spell-is-skipped-3008.md)**:
`SearchText` reads any string, and a product whose names it cannot spell is
logged and left out of the index rather than failing the read.

**Amended by
[ADR-392](ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)**:
the index holds a bounded number of each product's words rather than every one,
a seller lists a bounded number of products, and a product an operator suspended
is in no index.

**Amended by
[ADR-405](ADR-405-a-seller-keeps-a-bounded-number-of-drafts-and-the-search-first-reads-only-what-it-finds-3098.md)**:
the first read, `ProductSearchWarmUp`'s, takes only the products the search
finds rather than the whole catalogue, and a later one returns a product the
search does not find without its names.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
