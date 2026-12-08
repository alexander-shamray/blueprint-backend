# ADR-273 — Staff list orders behind a permission of their own, and a buyer shows only under a second (#2507)

**Decision.** Ordering answers `GET /v1/orders`, a list of every customer's
orders, to a caller holding `orders:list`. It is filtered by status, by when
the order was placed, by whether a review is outstanding and by order id, and
paged newest first
([E.6.15](../appendix-e-reference-domain.md#e615-the-staff-order-list)). **A
second permission, `orders:personal-data`, decides whether an order shows its
buyer**: the customer's id and the delivery address, one member that is there
whole or not at all. It is a claim the handler reads and not an endpoint policy
([§11.4](../11-identity-authorization.md)), it opens nothing by itself, and
without it the statement does not read those columns. No filter takes a
customer, so the list cannot be pointed at a person.

**It reads `ordering.OrderSummaries`**, [§6.6](../06-cqrs.md)'s projection, and
`ordering.OrderReviews` for the flag. The buyer's columns come from
`ordering.Orders`, the row an erasure anonymises, so an order it has anonymised
is listed with no buyer.
**Why.** Every staff read of an order took its id, the saga's here and the
payment's in Payments, so an operator who did not already know the id had a
database prompt. `orders:admin` was not reused: it overrides the ownership
check on a cancel, and a login that may look is not one that may act.
`orders:saga-read` was not widened, because whoever holds it was granted one
order's state and would have been given every customer's orders by a release.
One permission for both halves was rejected, since finding a stuck order needs
no name and no address, and a list is the read that leaves with the most people
in it. The BFF's order projection was rejected as the source: it is the buyer's
word, and it holds neither Ordering's status nor the review queue. Reading
`ordering.Orders` was rejected too, because it stores no total and an index for
this list would be paid for by every order placed, while the summary already
holds the row.
**Consequences.** The list is as fresh as the projection, and each order
carries the time of the newest event it has applied, so a row says how far it
has got. An order whose placement event is not yet applied is absent, and one
whose event was abandoned stays absent until it is replayed, which is when an
operator most wants to find it; the *Local lane stalled* and *Abandoned rows*
alerts ([§13.6](../13-observability.md)) are what say so. An order placed
before the projection existed is not in it at all. The table gains two indexes,
so each projected placement and status change writes more. Order ids match
whole, not by prefix, since an index on a GUID cannot seek the first characters
a person reads out. A cursor is a position in one fixed order, so it stays
usable when a filter changes between two pages, unlike
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)'s,
and a client that changes one mid-walk gets no refusal to tell it so. Nothing
records who read a buyer's details; a deployment that must answer that grants
the permission narrowly and adds the record.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
