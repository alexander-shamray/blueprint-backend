# ADR-291 — A product may be suspended by its source or by an operator, and Ordering's price projection keeps a suspended mark that no price clears (#2521), amending ADR-075

**Decision.** A published product may be suspended by its source and by an
operator: two independent flags, each lifted only by the side that set it,
and the product is for sale when it is published and neither is set.
Catalog announces the combined answer with two events in
`Common.Contracts.Catalog.V1`, `ProductSuspended` and `ProductResumed`, each
carrying the product's id alone, raised once per change of that answer and
stamped as
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
stamps a product's events, which this record amends to name both.
`ProductPriceProjection` writes them to `ordering.ProductSuspensions`, one
row per product holding the newest event's verdict and its stamp, and
Ordering binds both on its projection endpoint, `ordering-catalog-events`
([§9.8](../09-messaging.md)), with `ordering-svc` granted the read of their
faults that [ADR-192](ADR-192-fault-reads-stop-at-consumed-types-1702-amending-adr-190.md) asks for every type a
service consumes. A `MERGE`
under `HOLDLOCK` writes the row, and an event no later than the row's stamp
changes nothing. `ProjectedPriceReader` leaves out a product whose row says
suspended, so `PlaceOrder` refuses it as it refuses a product with no price
([§6.6](../06-cqrs.md)). The mark is the two events' alone: a price that
arrives for a suspended product is stored and does not make it orderable,
where a later price does override the withdrawal watermark. An order already
placed is untouched.
**Why.** The ERP exchange design gives the external system one reason to
take a product off sale, that it is not for sale there or was deleted, and a
person another, and neither side may lift the other's. The source sends
prices as well, so a mark that a later price cleared would let the next
import put back on sale a product an operator had taken off. The mark is a
table of its own for the reason the withdrawal watermark is: neither event
carries a currency, and a suspension must hold for a price row that does not
exist yet. A consumer needs only whether the product is for sale, so one pair
of events carries the combined answer rather than a pair per side.
**Consequences.** The record lands in three releases, the consumer first, as
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
orders. The first builds the contracts, Ordering's table, its statement and
the reader, and binds nothing. The binding and its broker grant follow in a
later part of #2521, a release ahead of the last, which brings Catalog's two
flags, the endpoints that set them, the events and
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
republish of each product's current mark: `ProductSuspended` for a product
suspended now, and `ProductResumed` for one suspended once and for sale now,
at its resumption's stamp. Until the binding lands §3.2's table names neither
event, and until Catalog raises them the table stays empty. Every order reads
the table
once per product, a seek on its primary key. An event that exhausts §9.8's
retries leaves the mark as it was, a product on sale or off it, until
Catalog's republish restores it, as for every event this projection takes.
A withdrawn product keeps whatever mark it had, which nothing reads past the
withdrawal.

**Amended by
[ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)**:
until a platform operator has a permission of its own, each flag has a route
and both routes take `catalog:write`, so "the side that set it" above reads as
"its side's route": the seller of an unbound product holds both flags.

**Amended by
[ADR-301](ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)**:
the operator's route now takes `catalog:admin` and checks no owner, so "the
side that set it" above reads as written again: the seller of an unbound
product holds the source's flag alone, and an operator the operator's on any
seller's product.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
