# ADR-308 — A text set's lock rests on a change that can touch only localisation rows (#2639), amending ADR-304

**Decision.** `SetTextCommand` locks the product's row before it loads the
product, as
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)
decides, because a change of a localisation alone can touch only its own
rows, not because it always does. On a published product a change of the
localised names, a localisation added or removed included, moves the product's
row too: `Product.SetText` raises `ProductRenamedDomainEvent`, which maps to
`ProductRenamed`, with a stamp that writes `LastEventAt`, as
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
stamps a product's events. A change of a localised description alone, and any
change of a draft's localisations, leaves the product's row untouched.
**Why.** ADR-304 gives the lock's reason as though every such change left the
product's row untouched, which a published product's rename makes untrue. The
changes that do leave it untouched are ones the product's row version never
checks, so the lock is still needed.
**Consequences.** The behaviour does not move; only the reason's wording does.
A reader of ADR-304 has to follow its amendment note to learn that the reason
covers some of a localisation's changes and not all of them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
