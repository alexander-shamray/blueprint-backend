# ADR-220 — The anonymous product search's whole-table read is bounded by the gateway's anonymous rate limit (#2215), amending ADR-073

**Decision.** `GET /v1/catalog/products` keeps
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)'s
`q` as it is — a contains-match with an upper bound on its length and no
lower one — and keeps admitting it to an anonymous caller, as
[§10.2](../10-api-gateway.md)'s `catalog-public` route does. The cost ADR-073
accepts, a search that matches rarely reading the whole table before it
answers an empty page, is bounded twice and by nothing else: how long one
read runs, by [§9.7](../09-messaging.md)'s request deadline,
`ServiceOptions.OperationTimeout`, which cancels the statement through the
token the handler passes it and answers 504
([ADR-066](ADR-066-a-request-past-its-hosts-deadline-is-answered-504.md));
and how often an address asks, by [§10.3](../10-api-gateway.md)'s `anonymous`
policy. `GetProductsValidator` sets no minimum on `q`, and the search's
statement takes no command timeout shorter than the deadline. This amends
ADR-073, whose consequences named the cost but not that an anonymous caller
can ask for it.
**Why.** The costliest search is one that matches nothing, and its cost does
not depend on its length: a one-character term that matches no name and a
long one that matches none both read every row the listing reads. A minimum
length refuses the short search that matches often, which is the cheap one,
and still admits the expensive one, so it bounds nothing. A command timeout
shorter than the deadline fails a legitimate page sooner than every other
request on the host is failed, once the catalogue is large enough to be slow,
which is the point at which ADR-073 replaces the contains-match rather than
narrowing it. Requiring a token to search would close a public listing for a
cost a reference catalogue does not have.
**Consequences.** Each address can ask for a whole-table read as often as
the `anonymous` window admits, each running up to the deadline, and many
addresses multiply it; the gateway's budget, which
[ADR-157](ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)
leaves to options, is the only bound on how often, and nothing in Catalog
notices a catalogue that has grown past the point where that read is cheap.
An adopter whose catalogue grows takes the exposure on with the route's
anonymity, and removes it by the replacement ADR-073 already names, not by a
bound on `q`.

**Amended by
[ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)**:
`q` is matched in each replica's memory and a page seeks and sorts every row
it found, so the short or common search this record calls the cheap one is now
the costly one, as much as the whole table, and a search also reads the whole
table as a replica's first read where the warm-up has not made it. The
deadline and the `anonymous` policy still bound both, and `q` still has no
minimum, until
[#2637](https://github.com/alexander-shamray/blueprint-backend/issues/2637)
bounds the first.

**Amended by
[ADR-309](ADR-309-a-searched-listing-page-is-cut-in-the-search-indexs-memory-2637.md)**:
a searched page is ordered and cut in the replica's memory and its statement
reads only that page's rows, so the common search costs the database a page,
not every row it matched; what it still costs the replica in memory, the
deadline and the `anonymous` policy bound, and `q` still has no minimum.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
