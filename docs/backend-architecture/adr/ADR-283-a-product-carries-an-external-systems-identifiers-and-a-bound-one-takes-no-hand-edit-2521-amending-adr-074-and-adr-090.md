# ADR-283 — A product carries an external system's identifiers, and a bound one takes no hand edit (#2521), amending ADR-074, ADR-075 and ADR-090

**Decision.** `Product` gains four members. `ExternalId` is what an external
system calls the product: up to 64 characters, unique among a seller's
products withdrawn ones included, and never changed once set. `Barcodes` is a
set of up to 20 strings of up to 64 characters, and one barcode names at most
one product of a seller that is not withdrawn. `AccountingName` is the
external system's name, which no customer read shows.
`MinimumRemainingShelfLifeDays` is whole days from zero to 3650, zero by
default. A product with an external identifier is **bound**: its source owns
the price and the first three members, and `ChangePriceHandler` and
`IdentifyProductHandler` refuse a hand edit of them with
`ProductErrors.OwnedBySource`, a rule failure
([§10.5](../10-api-gateway.md)). The name, the thumbnail and the margin stay
the seller's. The handlers judge the binding, not `Product`, because the
source's import edits through the same aggregate. Three endpoints join
[ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)'s,
behind `catalog:write` and its ownership check:
`PUT /v1/catalog/products/{id}/identifiers` sets the three members, each
whole, and binds the product when it names an external identifier;
`PUT /v1/catalog/products/{id}/minimum-remaining-shelf-life` sets the margin;
and `GET /v1/catalog/products/mine/{id}` reads one of the caller's own
products, withdrawn ones included, with the members no customer read shows.
Both writes are keyed under
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md).
A publication may carry barcodes, an accounting name and a margin, but no
external identifier. `ProductPublished` gains the optional `ExternalId` and
`Barcodes`, and a later change to either raises `ProductIdentifiersChanged`
with both, whole, stamped as
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
stamps a product's events, a fourth for that record's list. A change of the
accounting name alone, and of the margin, raises nothing. Both identifier
columns take `Latin1_General_BIN2`, and each rule is a unique filtered index:
on `(SellerId, ExternalId)` in
`catalog.Products`, and on `(SellerId, Barcode)` in `catalog.ProductBarcodes`
where `SellerId` is not null. A withdrawal clears its barcodes' `SellerId` and
keeps the rows. The handlers check both rules under range locks first, through
two `IProductRepository` members, since each check serves the write and takes
its locks in the write's transaction ([§5.6](../05-tactical-ddd.md)).
[ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)'s
run puts the identifiers on each `ProductPublished`, and stages a fourth event,
`ProductIdentifiersChanged` stamped `LastEventAt`, for each product not
withdrawn whose `LastEventAt` is later than its `PublishedAt`.
**Why.** The ERP exchange design gives the record to the external system and
the shop window to a person. An import that wrote over a seller's edit, or an
edit the next import wrote over, would leave neither side owning the product.
The identifier is the key every import matches on, so a changed one orphans
the product, and a reused one would match the withdrawn product that held it.
A barcode is what a successor product is sold under, so a withdrawal frees it.
The external system compares its identifiers exactly, where the database's
default collation ignores case, and EF Core compares a string key without
case unless told otherwise. SQL Server also ignores a trailing space, so the
validators refuse a space at either end. The unique indexes alone would let
two concurrent claims both pass the check and fail the loser with an
unhandled fault rather than a refusal. An event carries both members whole so
that a consumer replaces what it holds and the stamp orders two changes.
**Consequences.** During the rollout an instance of the previous release can
still reprice a bound product, and a withdrawal it makes leaves the product's
barcodes claimed until an operator clears their `SellerId`. Nothing unbinds a
product, and nothing imports one until #2499, so a bound product's price
cannot change until then; a seller who binds by mistake withdraws and
publishes again. A hand SQL write to either table needs `QUOTED_IDENTIFIER
ON`, which `sqlcmd` gives only with `-I`, because of the filtered indexes. No
consumer reads the new event or the margin yet, so this release publishes
ahead of its first consumer, Ordering's in #2523, against
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order. Until that consumer binds, the broker drops the event, and bound to a
queue an earlier release also reads, it would be skipped by that release's
replicas during the rollout. That consumer therefore takes the event on an
endpoint no earlier release listens on, and a republish fills in what was
dropped. The republish stages the new
event for a product only ever repriced too, since `LastEventAt` does not say
which event it stamped, and the event carries the identifiers the product has
now. Drafts and the two suspensions of the design are later records, after
their consumers ship a release ahead
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)).

**Amended by
[ADR-362](ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)**:
an import exists, so a bound product's price and identifiers change by its
source's records under `catalog:import`; the hand routes refuse them as before.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
