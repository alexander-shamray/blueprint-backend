# ADR-415 — A changed price records how late it reached Ordering

**Decision.** Ordering measures the age of a price change once its own copy of the price has changed, and a ticket is
raised where two changes within 30 minutes were each more than two minutes old.

1. **Only a changed amount is measured.** `ProductPriceProjection` records a sample where the row was there and its
   `Amount` became another. A first price, a redelivery, an event older than the row and a republish
   ([ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md))
   of a price that did not move record nothing. The sample is taken after the write has committed
   ([ADR-018](ADR-018-reactions-happen-after-commit.md)).
2. **A republish that mends a wrong price is measured**, usually as days late, because the price was. Its age is taken
   from the stamp it carries, the product's newest event, so it may understate how long the price was wrong.
3. **The instrument is Ordering's own**, `pricing.copy.lag` on `PriceCopyMetrics`, with bounds up to an hour and no
   tag.
4. **The alert is `PriceCopyLate`**, a ticket. It counts the changes above 120 seconds, where `OutboxBrokerLaneStalled`
   pages, so a retry that heals itself is not late. It asks for a second one and counts a new series at its value, as
   [ADR-412](ADR-412-an-alert-asks-for-a-second-failure-and-counts-a-new-series-at-its-value-and-its-cases-run-in-ci-3083.md)
   has it, and adds the replicas up.
5. **Two clocks take part, and that is accepted.** The change is stamped by Catalog and aged by Ordering. An age below
   zero is recorded as zero.

**Why.** Ordering charges what `ordering.ProductPrices` holds, so a price that arrives late is charged wrongly in the
meantime. The orders placed then succeed, or are refused as dearer than a quote that already has a cut price.
[§13.7](../13-observability.md#137-starting-slos) named that as a gap: `messaging.delivery.lag` stops before a handler
runs, and `projection.lag` never sees another service's events. A sixth instrument on `MessagingMetrics`, recorded for
every handler, was rejected. A handler does not tell its caller whether it changed anything, so a republish on a healthy
table would report ages of days, and the shared bounds end at 30 seconds. A percentile was rejected for the alert,
because a shop may change a handful of prices in an hour and one of them would be the p95.

**Consequences.** A price that never arrives is not measured, so a quiet alert does not say the copy is right. The
alerts that see it are `ErrorQueueDepth`, `QueueWithoutConsumer` and `OutboxBrokerLaneStalled`, and
[the runbook](../../runbooks/price-copy-late.md) says so first.

A republish that mends two or more prices raises the ticket with nothing slow, and whoever runs one has to expect it.
One late change raises none, so a shop that changes one price in half an hour is not told that it was late.

A Catalog clock that runs ahead hides that much of every delay. The other tables Ordering keeps from Catalog's events
still have no signal. Each would need an instrument of its own, for the reason this one is Ordering's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
