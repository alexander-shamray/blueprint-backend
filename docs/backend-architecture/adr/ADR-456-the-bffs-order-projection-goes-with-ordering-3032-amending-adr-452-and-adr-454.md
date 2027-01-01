# ADR-456 — The BFF's order projection goes with Ordering (#3032), amending ADR-452 and ADR-454

**Decision.** The buyer's order projection ([ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)) is
Ordering's part of the BFF, whole: its tables, its queues and every event on them, the reads, the stream and the
assistant's order tools over it, its gauge, and `tools/bff-replay`, which rebuilds it. Each of the BFF's files says
`// Removed with: Ordering` on its first line, as
[ADR-454](ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md) has it, also where the
event in it is Catalog's, Payments', Receipts' or Shipping's, and the tool's `EntryPoint.cs` says it for its directory.
A migration that only the order tables need is such a file. The first migration made the inbox too, so its order half is
a partial method in a file of its own, and the operations are the ones that were applied. What holds no marker follows
from the files that went: [`tools/remove-service`](../../../tools/remove-service/README.md) takes the gone rows out of
the snapshot and of each kept migration's model, and out of `bff-svc`'s grant each contract context the BFF's bus no
longer names. The messaging gate's `removed.txt` gets a second kind of line, `Web.Bff consumes OrderPlaced`, because the
BFF's row stays while what it heard does not. An erasure asks each `IErasureStep` the host registers, and the orders are
one; the saved addresses stay in the handler.
**Why.** Without Ordering nothing places an order, so the other services' events would write rows that never get an
owner: a gauge that only grows, a page for the operator, and an order list that is always empty. One file a publisher
was rejected for that reason, and because one statement writes what several of them say. So was deleting every
migration and writing one that makes what is left: an adopter who removes Ordering from a platform that runs keeps its
history, and the tables that stay are the ones already there. Leaving the order tables mapped and empty was rejected
too, since each release would go on carrying tables nothing writes.
**Consequences.** On a database that had the projection, the order tables and their rows of `__EFMigrationsHistory` stay
until an operator drops them: the migrations that could take them down are gone with the service. They hold personal
data that no erasure reaches any more, so dropping them is a step of the removal, and the tool's README says so.
A removed Payments, Shipping, Receipts or Catalog leaves its events in the projection, which then never arrive; they
go when the contract types do. The BFF keeps its bus for erasure. `removal-build` runs the model against the snapshot
after every removal, the broker's gate and the messaging gate, and each has to refuse a mistake planted for it.
**Amended by [ADR-457](ADR-457-the-bffs-erasure-goes-with-privacy-and-its-bus-stays-3032-amending-adr-454-and-adr-456.md)**: the
erasure goes with Privacy, and the BFF keeps its bus with nothing on it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
