# ADR-454 — The BFF keeps a service's part in files of its own, and a removal takes them (#3032), amending ADR-443

**Decision.** What the BFF does over one service stands in files that name it on their first line, as a shared suite's
do: `// Removed with: Notifications`. The host calls that part through partial methods, which the file
`Program.<Service>.cs` implements, so the call compiles to nothing once the file is gone.
[`tools/remove-service`](../../../tools/remove-service/README.md) deletes those files for one removed service and not
only for all of them, and with them the BFF's link to the service's `.proto`, the line of its Dockerfile that copies it,
the stub and the suites that prove the part, and the keys of its Compose units, which stand in a marked block. So the
`.proto` is no longer kept for the BFF, and [ADR-443](ADR-443-remove-service-keeps-a-proto-a-caller-compiles-3032-amending-adr-439.md)'s
rule holds for a caller that has no such part: Shipping's read of an address, and each part of the BFF not split out
yet. The composite host's defaults lose every client that dials a port of the removed service, split out or not. The
parts land one service at a time, Notifications' devices and preferences first. The gate for each is the BFF's own build
on what the removal left, which has to refuse a link to a `.proto` that is not there.
**Why.** ADR-443 kept the caller for whoever puts another service in the owner's place. But the gateway's routes, the
realm's clients and the alerts of a removed service already go, so what was left was a route that answers 503 for ever
and a contract nobody serves. An adopter who writes a new service writes its contract too. Cutting the BFF whole on the
empty platform was rejected: its sign-in, its error shape, its address book and its assistant are the platform's, and
CI would then prove nothing of them there. Marked blocks inside `Program.cs` were rejected for C#, because a partial
method is checked by the compiler with the part there and with it gone, and a block is not.
**Consequences.** The composition root no longer shows every route in one place: a reader opens one more file a service.
A file of the BFF that uses a part and carries no marker fails the build after a removal, and not before, so it is
`removal-build` that finds it. The handler that forwards a caller's own token stays with no caller once Notifications
is gone, for the next hop that acts for the buyer and for the composite host's suite, which proves it. The BFF's charts
keep `push.apps`, empty, which renders nothing and which no host then reads.
**Amended by [ADR-455](ADR-455-the-bffs-own-grant-goes-with-the-last-hop-that-presents-it-3032-amending-adr-454.md)**: a
part several services share goes with the last of them, and the BFF's own client credentials are the first such part.
**Amended by [ADR-456](ADR-456-the-bffs-order-projection-goes-with-ordering-3032-amending-adr-452-and-adr-454.md)**: the
order projection is Ordering's part whole, with its migrations, its queues and the tool that rebuilds it.
**Amended by [ADR-457](ADR-457-the-bffs-erasure-goes-with-privacy-and-its-bus-stays-3032-amending-adr-454-and-adr-456.md)**: the
erasure is Privacy's part, and a file of two parts that needs both names both services.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
