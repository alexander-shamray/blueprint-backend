# ADR-423 — A sale closed by hand is settled by a read that began after the close, by the platform's clock too (#3014), amending ADR-370

**Decision.** The last page of a stock read settles a sale document a person closed only where the close is earlier than
both the figures' `asOf` and the moment the platform began that read. This amends
[ADR-370](ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)'s
settlement, which asked for the first alone. An accepted document is settled by its number, as before.

`FlowRead.Began` carries that moment. For a read of everything it is when the first page was asked for. A read of
changes that goes on over several pages keeps no start of its own, so the end of the read before it stands in, which is
earlier.

**Why.** `asOf` is the ERP's clock and the close is the platform's. With an ERP clock that runs fast, a sale posted and
closed while its figures were being read looked older than they were. It was settled against figures that did not count
it, and its goods were for sale twice until the next read. Inventory already caps the same `asOf` at its own clock, for
the age of the figures.

`asOf` is still asked for, because a connector may answer with figures it read earlier, and only it knows when.

Capping at the moment the last page arrives was rejected: a read of many pages takes minutes, and a close inside them
would still pass. A column for the start of a read of changes was rejected too, since the end of the read before is
already kept and is wrong only on the safe side.

**Consequences.** A close that falls between the last read's end and a read of changes of several pages is settled one
read later than it could be. Until then the shop shows less than it has, never more. A connector that both answers with
old figures and runs a fast clock can still settle a sale early, and nothing here can tell.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
