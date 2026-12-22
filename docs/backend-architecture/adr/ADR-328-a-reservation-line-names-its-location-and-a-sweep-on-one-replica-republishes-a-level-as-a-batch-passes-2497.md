# ADR-328 — A reservation line may name its location, StockReserved answers where each line is held, and a sweep on one replica republishes a product's level when a batch passes its sellable-until instant (#2497, amending ADR-318)

**Decision.** `ReserveStock`'s `StockLine` gains an optional `LocationId`, an
init-only member added under [§9.2](../09-messaging.md)'s additive rule: a line
that names a location is held there or the reservation fails, and the lines that
name none take
[ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)'s
default allocation; `ReserveStockMapper` refuses an empty one as malformed.
`StockReserved` gains an optional `Lines`, each a `ReservedLine` of product,
quantity and the location holding it, and a repeated `ReserveStock` is answered
with the lines as they are held now, an amendment's quantities included.
`ExpirySweepService`, a `SwitchedPollingWorker` in Inventory's API host, runs a
pass at start and every fifteen minutes, each dispatching
`SweepExpiredStockCommand`. In its transaction
`SqlStockLedger.SweepExpiredAsync` takes the `inventory.expiry-sweep`
application lock without waiting, and a pass that cannot take it writes nothing;
it reads from `inventory.ExpirySweeps` the instant the last pass swept through,
the first pass adding the row from the beginning, finds the batches at enabled
locations whose sellable-until instant falls after it and at or before the
database's now, at most 500 and every one tied with the last, writes the level
of each of their products under its lock in ProductId order, and moves the mark
to that now, or to the last instant taken when the bound stopped it, in which
case the next pass starts at once. Each level written is published as
`StockLevelChanged`. A batch at a disabled location is left to the enable, which
writes the level of every product held there.
**Why.** A sourcing step names where a line is filled, so the command has to
carry the place and the answer has to say where each line landed; Ordering
records it on its lines once #2523 gives them a location. The member is
init-only rather than a positional parameter with a default because every
constructor takes a positional parameter, so the contract-shape gate reads it as
new and required, and a payload written before it would then break its reader.
Catalog's copy of a level moves only when an event says so, while a read works
the level out as of now: without the sweep a batch past its sellable-until
instant would stay in the listing until something else wrote the product. The
mark is an instant on the database's clock, the one sellable-until is compared
with, so a pass misses nothing that passed between two passes whatever the
hosts' clocks say; the application lock keeps two replicas from writing and
publishing every level twice, and a pass gives up rather than queues because the
pass that holds it does the work. The interval is a constant rather than the
design's `Inventory:Stock:ExpirySweepInterval`, which was rejected because no
environment would set it ([§15.4](../15-cicd-deployment.md)).
**Consequences.** Catalog's copy of a level can trail a passed batch by up to
the interval, though Inventory's own reads do not. A swept product's level is
written and published even where it has not moved, as when the passed batch held
nothing. The first pass after the migration finds every batch already passed,
about five hundred at a time. Until the rest of #2497 lands, nothing but a test
writes a sellable-until instant, so a deployment's sweep finds nothing;
`StockLevelChanged` still says nothing of the location whose figure moved; and
every location still settles a line at fulfilment. This amends ADR-318's
consequences that no contract carries a location, so that every `ReserveStock`
line takes the default allocation, and that `StockReserved` says nothing of
where.

**Amended by
[ADR-358](ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)**:
an order's lines carry the location to `ReserveStock` and keep the one
`StockReserved` answers with.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
