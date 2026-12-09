# ADR-281 — Version 2 of four contracts carries decimal quantities, and a message is published in one version (#2485), amending ADR-012

**Decision.** `OrderPlaced` and `OrderConfirmed` in
`Common.Contracts.Ordering.V2`, and `ReserveStock` and `StockLevelChanged` in
`Common.Contracts.Inventory.V2`, carry quantities as decimals. An order line
also carries its own id and its product's unit, `OrderPlaced` the amount to
authorise beside the total, and `ErasedUnder`, optional in version 1, is
required on both order events. No message is published in both versions. A
breaking change goes out in this order, each step once the one before it runs
in every deployment:

| Release | What it does |
|---|---|
| 1 | Every consumer takes both versions, and producers publish version 1 |
| 2 | Producers publish version 2, and the saga still answers a version 1 `OrderPlaced` in version 1 |
| 3 | The version 1 handlers and contracts are removed, once no version 1 message is left ([§9.2](../09-messaging.md)) |

The quantity columns stay integers in release 1 and become `decimal(19,3)` in
release 2. Release 1 reads each of them whether it is an integer or a decimal:
`QuantityTypeMapping` for EF Core, and for Dapper a cast in the SQL where the
row is built through a constructor, or a row with settable properties, which
Dapper converts into. Until its column is a decimal, a consumer that stores a
quantity refuses a version 2 message with a fraction in it, through
`WholeQuantity`, and never rounds it.
The saga answers in the version it was started with: a version 2 `OrderPlaced`
sends a version 2 `ReserveStock`. Payments records version 2's total, because
the total is what the saga asks it to authorise; the two change to the
authorisation amount in one release. `PublishProductValidator` goes on refusing
every unit, step and tolerance but
[ADR-268](ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)'s
defaults until release 2 runs in every deployment.
**Why.** An integer cannot say 1.25 kilograms, and a changed member type is a
new version ([§9.2](../09-messaging.md)). That section had the publisher emit
both versions for a window. A consumer that takes both, which every consumer
has to before the older one can go, would then handle each order twice: the two
copies have different message ids, so the inbox passes both, and the saga
faults on a second `OrderPlaced`. Publishing one version and then the other
needs nothing of a consumer but
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order. The columns are not widened in release 1 because a migration runs under
the release before it ([§7.4](../07-persistence.md)), and the release before
this one cannot read a decimal there. EF Core asks the reader for an integer
and throws, and Dapper finds no constructor that matches a positional row; the
tests that widen a column under release 1's code fail in both ways without the
mapping and the casts. A second column beside each, written by both releases,
was rejected: it is the same number of releases, and the stock ledger's guarded
statements would have to keep two counts equal. The fraction is refused because
SQL Server cuts it to fit an integer column and reports nothing, so the order,
the ledger and the buyer's view would each hold a number nobody ordered.
**Consequences.** Nobody can order by weight after release 1, or after release
2 until the validator's rule is lifted. A version 2 message with a fraction
that reaches release 1 goes to the error queue, which can happen only if a
producer is released out of order. Nothing in the build knows what every
deployment runs, so the order is kept by whoever releases. It binds a service
outside the platform as well: one that consumes a version 1 event here needs
the version 2 handler, and the grant for it, before release 2. The code has two
handlers for four messages until release 3, and the chapters' listings print
version 1 until then. Release 2 has state to mind besides the columns. The
domain events on the outbox's local lane and the cached product carry integer
quantities as JSON, and an instance of release 1 that reads a decimal one
fails.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
