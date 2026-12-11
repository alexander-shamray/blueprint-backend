# ADR-321 — A location is enabled and disabled on a running system, its stock source changes only while nothing there is open, and an external one counts only on recently confirmed figures (#2497, amending ADR-317 and ADR-318)

**Decision.** An operator holding `inventory:admin` enables or disables a
location through `PUT /v1/inventory/locations/{id}/enabled`, and hands its
quantity on hand to the platform, `Local`, or to another system, `External`,
through `PUT /v1/inventory/locations/{id}/stock-source`, both convergent
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md));
`GET /v1/inventory/locations` returns each location's source and `StockAsOf`,
the instant an import last confirmed its stock. Enabling or disabling a location
writes the level of every product it holds in the same transaction and publishes
`StockLevelChanged` for each; a repeat moves nothing and publishes nothing. The
flag is written by `SqlStockLedger.SetEnabledAsync`'s statement rather than
through the aggregate, and that write is the first lock the transaction takes;
every ledger statement that may add a product's row at a location,
`SqlStockLedger.SetOnHandAsync` and `MoveAsync`'s increases, itself holds that
location's row until its commit before any product's lock, several locations in
id order, and `IStockLedger.HoldAsync` takes the same hold for a caller that
reads the source under it. An `External` location is enabled only when its
`StockAsOf` is no older than `Location.EnableMaxAge`, and the check reads the
row under the flag's write; the age is checked when the flag changes, so a
repeat of an enable succeeds however old the figures have grown since, and
nothing disables a location whose figures go stale. The source changes only on a
disabled location with nothing committed and no line of a held reservation, and
the change clears `StockAsOf`; the row version refuses a change an enable
overtook. A count by hand at an `External` location is refused, its source read
through `HoldAsync`. A location is created `Local` and never confirmed, and the
migration makes every existing one so.
**Why.** #2497's locations have to be switched on and off on a running shop, and
a location counted by another system must not start counting figures nobody has
confirmed lately. A commitment taken under one settlement rule must end under
it, so the source cannot move while anything at the location is open, and a
count by hand at an `External` location would be overwritten by its next import.
The flag and the levels it moves are written together because a level is a sum
over enabled locations: written apart, Catalog's copy would hold levels the flag
no longer gives. The ledger writes the flag for the reason
[ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)
writes stock: the levels are recomputed in SQL under each product's lock, and
they must read the new flag inside the transaction that sets it. The location is
held before any product, by the flag's writer and by every statement that adds a
row there alike, so no row appears at a location while its flag moves and missed
by the recomputation, and the two orders never meet in a deadlock. The age is a
constant rather than an option because no environment yet sets it
([§15.4](../15-cicd-deployment.md)): the import that confirms a location's
figures, and so the cadence the age has to fit, is still to come.
**Consequences.** Until the stock import lands nothing sets `StockAsOf`, so an
`External` location can be made but not enabled, and every location still
settles a line at fulfilment. A disabled location's stock leaves every level at
once while the reservations it holds run their course: a release or a fulfilment
there still moves its counts, and an amendment's increase may take what it has
free. A hand count or an amendment's increase at a location waits while that
location's flag moves, and a rename or re-rank racing an enable or a disable is
refused as stale. Enabling a location that holds many products is one
transaction over all of them, and nothing stops every location from being
disabled, which leaves nothing available. This amends ADR-317's consequences
that nothing enables a location and that the first cannot be disabled, and
ADR-318's that nothing enables one and that every statement of `SqlStockLedger`
takes its product's row lock first: a location's hold or flag write now comes
before any product's lock.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
