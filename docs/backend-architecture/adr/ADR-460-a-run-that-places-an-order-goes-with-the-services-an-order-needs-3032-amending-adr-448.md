# ADR-460 — A run that places an order goes with the services an order needs (#3032), amending ADR-448

**Decision.** `tools/remove-service` takes the game days, `tools/game-day/` with its workflow, with Catalog or Ordering,
whichever goes first. It takes `deploy/compose/walk-an-order.sh` with any of Catalog, Inventory, Ordering, Payments and
Shipping, and with it the step of `compose.yml` that runs it and the release gate's run of two versions on real servers,
`two_versions.py` and `release-gate.yml`, whose check is that walk. Each says so on its first line, or on the second
under a `#!`, and a step or a paragraph that shares a file stands in a marked block. While the game days stand, a suite
of theirs that reads the scenario of a removed service goes with that service. `gates_after.py` runs those that are
left, but for one that waits out real grace periods and two that read Ordering's scenarios alone.
**Why.** Nearly every scenario that no other removal takes acts on Ordering: by an order, by the traffic the harness
sends, by a row planted in its database or by a message to its queues. An order needs a product of Catalog's to name,
and the traffic reads the catalogue.
[ADR-448](ADR-448-a-removed-service-takes-the-alerts-only-it-could-raise-3032-amending-adr-447.md) kept `coverage` alone
green, so on the empty platform the harness stood with no scenario that could run, the shared alerts' scripts acting on
services that were gone, and its own suites failed. Keeping it idle for an adopter's scenarios was rejected, as an idle
grant and an idle store were in
[ADR-455](ADR-455-the-bffs-own-grant-goes-with-the-last-hop-that-presents-it-3032-amending-adr-454.md) and
[ADR-458](ADR-458-the-object-store-goes-with-the-upload-it-is-for-3032-amending-adr-447.md): what it waits for, and how
it puts the stack back, is written for an order. A load run keeps its engine
([ADR-450](ADR-450-a-load-run-is-an-engine-and-a-journey-and-a-removal-takes-the-journey-3032-amending-adr-448.md))
because that engine knows nothing of what it drives. The walk ends when the buyer reads that the goods have left, so it
needs all five services, as Compose's README already says of it.
**Consequences.** On the empty platform the Compose smoke still proves that every host is healthy, and not that two
hosts talk. An adopter writes a walk of their own and adds its step. With Payments goes the suite of the harness's
broker, and with Notifications or Shipping the one that restores a stack left half caused. A scenario that stays may
still act on a host that went, as `queue-backlog`'s lost consumer is Shipping's worker, and that phase cannot be caused
then. The release gate's comparison of the definitions stays, and nothing runs the two versions on real servers until
someone writes that check again. The runbooks that stay are fiction until they are drilled, and nothing in the tree says
which were. `removal-build` plants a workflow watched on `main` that no workflow is named for, and the alert check of
the pipeline gate has to refuse it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
