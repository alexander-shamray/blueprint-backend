# ADR-332 — An external location's figures are an import's, whose final page settles the sales they count, and StockLevelChanged names the location whose figure moved (#2497, amending ADR-318, ADR-320, ADR-321 and ADR-328)

**Decision.** `POST /v1/inventory/imports/stock`, `ImportStockCommand`, sets the
stock of one `External` location from a read of the system that counts it,
under a permission of its own, `inventory:import`, and convergent
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)).
A read is `Changes`, in which silence about a batch means it has not moved, or
a `Snapshot`, in which it means there is none; either may span pages, each one
transaction, and only its final page carries `AsOf` and `SettledOrderIds`. A
record is absolute: it sets its batch's quantity, expiry and sellable-until
instant, the expiry less the product's margin
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
which the sender works out since Inventory knows no product; where a page names
a batch twice the later record stands. One the ledger cannot hold is refused
alone, with a `StockRefusals` code, and the rest apply; an expiry with no
sellable-until instant at or before it is such a record, since only that instant
is compared with the clock. A quantity below
what the location has committed is accepted. A reservation line is now
committed until it is released or settled, and carries a settled mark:
fulfilment settles a line at a `Local` location and lowers on hand there, and
at an `External` one does neither, where the final page settles every line
there of the orders it names. A settled line is never moved again, by a
release, a reinstatement, an amendment or a repeat: an amendment sets its
quantity and takes or returns nothing, and a product an amendment adds where
the order is settled is settled from the start. One settled while its order is
released is marked and moves nothing, and a change of a location's stock source
marks every line fulfilled there. The final page, in the same
transaction, sets to nothing every batch a snapshot did not name and sets
`StockAsOf` to `AsOf`, or to the database's now where `AsOf` is later. It also
records each product the location then sells less of than it has committed,
which `inventory.import.shortfall` counts once until it clears
([§13.3](../13-observability.md)). An unknown location is a 404 and a `Local`
one is refused; a disabled one is taken. `SqlStockLedger.ImportAsync` writes
all of it in SQL, holding the orders, then the location, then the products,
each in id order. `StockLevelChanged` gains optional `LocationId` and
`LocationAvailable`: one is published for each location whose figure a
statement moved, `QuantityAvailable` is still the sum over enabled locations,
and `LocationAvailable` is that location's part of it, nothing while it is
disabled. An import publishes a level only where the location's part moved,
where an enabled location is given its first figure of a product, even nothing,
or where the product's level is no longer the one last written, as when a batch
has passed its sellable-until instant and the sweep has not yet come to it.
**Why.** The figure of a location another system counts lags the platform by the
sales that system has not posted. Ending a commitment at fulfilment would show
those goods as available until the next figure arrived, and lowering on hand
there would be overwritten by it, so the sale has to leave both together, and
only the figures' own sender knows which sales they count. An earlier page
settles nothing because the page carrying the lowered batch may be another one,
and a unit under-reported for a moment is safe where one shown twice is not. A
figure below what is committed is the shelf's truth, which a person can be
asked to look at again and an import cannot. The settlement is the ledger's SQL
rather than the aggregates' because one page settles many reservations and
[§6.3](../06-cqrs.md) admits one modified aggregate a transaction. The caller
is a service, so its permission is not the operator's: one token would
otherwise both set the figures and enable the location that counts them. The
route is convergent rather than keyed because that one caller sends a location's
pages in order and never an older read after a newer one, so the stale repeat
that ADR-058 keys a route against does not arise.
**Consequences.** Nothing calls the route until an exchange service exists, and
no login the realm ships holds the permission, so no deployment's figures change
by this alone. The gateway's `inventory-admin` route matches the path and asks
for `inventory:admin`, so a caller holding the import's permission alone
reaches it only inside the cluster. Nothing checks the order pages arrive in: a
caller that sent an older read after a newer one would restore older figures
until its next. A page naming products Inventory has no row for may deadlock
with another writer, and the victim is retried. A refused record of a snapshot
leaves its batch unnamed, so the final page sets that batch to nothing. Batch
codes the column's collation reads as one are one batch, and a batch's row
outlives its last unit. A read settles a bounded number of orders,
`ImportStockCommand.MaxSettledOrders`, and what is over it stays committed until
the next. An order whose sale is never named stays committed for good, which a
person sees only as stock that does not come back. An order released after its
sale was posted under-reports its goods until the source takes the sale back.
A replica of the release before this one ends a line's commitment at fulfilment
and sets no mark, so a location is made `External` only once every replica runs
this one, and the change marks what such a replica left.
`Location.EnableMaxAge` stays a constant. This amends
[ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)'s
definition of what a location has committed,
[ADR-320](ADR-320-a-held-reservation-follows-an-amended-orders-revisions-and-an-increase-the-ledger-cannot-cover-is-kept-as-a-shortfall-2488.md)'s
rule that an amendment moves every product it names,
[ADR-321](ADR-321-a-location-is-enabled-and-disabled-its-stock-source-changes-only-while-nothing-there-is-open-2497.md)'s
rule that a line of a held reservation holds the stock source, which a settled
one no longer does, and its consequence that nothing sets `StockAsOf`, and what
those and
[ADR-328](ADR-328-a-reservation-line-names-its-location-and-a-sweep-on-one-replica-republishes-a-level-as-a-batch-passes-2497.md)
each left to this one: that every location settles a line at fulfilment, that
`StockLevelChanged` says nothing of where, and that nothing but a test writes a
sellable-until instant.

**Amended by
[ADR-358](ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)**:
a settled line holding nothing is moved when an amendment puts its product back
from another location.

**Amended by
[ADR-368](ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)**:
Exchange calls the route, for one deployment-named ERP, at
`ImportOptions.StockInterval` for each `External` location, under the first
client to hold `inventory:import`. It names no settled order until its export
lands.

**Amended by
[ADR-370](ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)**:
the last page of a read names the orders its figures count.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
