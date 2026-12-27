# ADR-392 — A product gives the search index a bounded number of words and a seller lists a bounded number of products (#3009), amending ADR-293, ADR-301, ADR-306 and ADR-312

**Decision.** `ProductSearchIndex` holds at most
`ProductSearchIndex.MaxHeldWords` words of one product, taken a word from each
of its names in turn, its own name first, and leaves the rest unread. A seller
has at most `Product.MaxListedPerSeller` products published and not withdrawn:
at that number both publications, `PublishProduct`'s and `PublishDraft`'s,
answer `product.listing_full`, a rule failure, until one is withdrawn. A product
nobody sells is counted for nobody. An operator's suspension
([ADR-301](ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md))
takes the product out of every replica's index until it is lifted, so no search
and no suggestion finds it; a source's suspension does not, and the listing
without a search shows both as before. A word one product alone holds is stored
with that product's id rather than with a set of one.
**Why.** Each replica holds every listed product's words
([ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)),
and only each field was bounded: one `catalog:write` account could list products
of twenty localisations, each name full of distinct words, until every replica
passed its memory limit, read the same rows again at its restart and passed it
again, and well before that each search scanned millions of words. A bound per
product alone leaves the number of products open, and one per seller alone
leaves what each costs open, so there are two. The words are taken in turn
because the alternative, whole names in order, would leave a product with many
locales unfindable in the last of them. The operator's flag is the one that
already says a person on the platform took the product off sale, and a second
flag for search alone would be a second route, column and permission check for
the same act.
**Consequences.** A probe on 2026-12-25, with the bounds at 64 words and 5,000
products, filled the index with one seller's worst names found: 146 MiB of
managed heap, and up to two thirds of a second for a word's scan, where before
these bounds 2,000 such products took 390 MiB and over a second. The chart's
limit for `catalog-api` is `resources.limits.memory` in
`deploy/helm/catalog/values.yaml`; one seller at both bounds stays inside it,
and three together would not, since nothing bounds the sellers, whom a
deployment admits. The supported catalogue is 50,000 listed products of one
short name, which the same probe held in 51 MiB; a larger one, or one of many
locales, is measured and the limit raised first. A name's words past the bound
are not found, which a product of a few locales with ordinary names never meets.
A seller with a larger assortment cannot list it until the constant is raised,
which is a release, and a seller already past the bound keeps what is listed and
publishes nothing more. The count takes no lock, so publications in flight
together may pass the bound by as many as they are, which costs memory and
breaks no rule. A search no longer finds what an operator suspended, where it
did before, and lifting the suspension restores it at the next search.

**Amended by
[ADR-405](ADR-405-a-seller-keeps-a-bounded-number-of-drafts-and-the-search-first-reads-only-what-it-finds-3098.md)**:
a seller's drafts are bounded too, and a replica's first read no longer takes
the products the search does not find.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
