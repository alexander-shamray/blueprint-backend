# ADR-318 — Stock is kept per location and batch, and a line naming no location goes whole to the first enabled location that has every such line (#2497, amending ADR-317)

**Decision.** Inventory keeps a product's stock in three rows. A row per
location, product and batch code, `StockBatches`, holds a quantity on hand, an
expiry and a sellable-until instant; the code is empty, and both instants
absent, for stock that has no batch, which is all stock counted by hand. A row
per location and product, `LocationStocks`, holds what the location has
committed: the quantity of its reservation lines that are neither released nor
fulfilled. The product's own row, `StockItems`, holds its level, the sum over
enabled locations of sellable on hand less committed, none below zero, and the
stamp that is each level event's `OccurredAt`. Sellable on hand counts a batch
until its sellable-until instant, which the ledger's statements and every read
compare with the database's clock, `StockArithmetic`'s SQL being the one
spelling of both; a read works the level out as of now. Every statement of
`SqlStockLedger` takes its product's `StockItems` row lock first, in ProductId
order, so that lock orders a product's changes at every location and the stamp
orders its events ([§7.3](../07-persistence.md)). A reservation line is held at
a location: a line that names one is taken there or not at all, and the lines
that name none go whole to the first enabled location, by rank and then code,
at which every one of them is available in full, never split across two; where
none has them all, the reservation fails naming what the first lacks. A release
gives a line back at its location, and a fulfilment ends its commitment and
lowers on hand there by as much, the earliest-expiring sellable batch first.
`PUT /v1/inventory/stock/{productId}` sets the stock with no batch at the
location its optional `locationId` names, or at the only location while there
is one, and is refused where the location would then sell less than it has
committed. The migration moves each product's pool onto
[ADR-317](ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md)'s
first location, on hand being what was available and reserved and committed
what was reserved, and places every held reservation line there.
**Why.** A shop that keeps stock in several places cannot sell from one pool
per product, and goods that expire cannot be sold from a count that does not
know when. Whether a batch is still sellable is a comparison with a clock, so
it is made in SQL on the database's clock, the one a sweep that republishes
levels as batches pass will read; a check in C# would compare with another.
The product's row is kept rather than dropped because Catalog keeps the newest
level of a product by its event's time, so one stamp per product has to order
every location's changes. A line naming no location is not split because
splitting an order across places is a sourcing decision, which a caller makes
by naming locations; with one location the rule is today's check.
**Consequences.** The rule that a count may not fall below what is committed
leaves the `StockItem` aggregate for the ledger's SQL, so it is tested against a
database rather than in a domain test, and a read of a level sums three tables
where it read one column. Until the rest of #2497 lands: no contract carries a
location, so every `ReserveStock` line takes the default allocation and
`StockReserved` and `StockLevelChanged` say nothing of where; nothing enables a
location, so that allocation is the first location's, today's behaviour; no
batch, expiry or sellable-until is written but by a test, since the stock import
that sets them is still to come; and every location settles a line at
fulfilment, an external one's rule waiting for the stock source. This amends
ADR-317's consequence that a created location holds no stock: a disabled one may
hold a count set by hand, which counts towards no level until it is enabled.

**Note, 2026-12-28.** A count by hand is now all the product has at the
location, not its stock with no batch alone: it replaces the coded batches an
import left there before the location became `Local`
([ADR-321](ADR-321-a-location-is-enabled-and-disabled-its-stock-source-changes-only-while-nothing-there-is-open-2497.md)),
which no import would ever lower again. And an upgrade across this decision's
migration, `KeepStockPerLocationAndBatch`, needs downtime: it drops
`StockItems.Reserved` in the release that stops using it, against
[§7.4](../07-persistence.md)'s one release per step, so a replica of the release
before fails on every reservation once the migration has run. Stop Inventory's
hosts, migrate, then start the new release.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
