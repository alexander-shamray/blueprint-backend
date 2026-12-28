# ADR-341 — The buyer's order detail says what its total is made of, as Ordering added it up (#2492), amending ADR-151, ADR-329, ADR-337 and ADR-339

**Decision.** The buyer's order detail gains `breakdown`: the subtotal, the
discount, the charges together and each by its kind, the tax, and whether the
prices include it. Each line gains its discount, its tax and its rate. The list
and the proposal carry none of them
([E.6.10](../appendix-e-reference-domain.md#e610-the-buyers-order-read)).
`OrderProjection` takes them from `OrderPlaced`, `OrderConfirmed` and
`OrderAmended`. The order's parts are one JSON column, `bff.Orders.Breakdown`,
and the line's are three columns of `bff.OrderLines`, all nullable with no
backfill. The parts are written with the total and never apart from it: an event
that writes the total writes them, or null where its publisher does not say all
of them, and one that finds a total leaves both. They are stored with the
revision they came at, and the read shows them only where it is the row's. The
BFF adds nothing up.
**Why.**
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)
put charges and discounts into the total beside the tax ADR-337 had put there,
so the lines a buyer is shown no longer have to sum to what they pay, and
nothing on the page said why. Ordering computes each figure once and rounds each
line on its own
([ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)),
so a client or a BFF that worked a tax out again could differ from it by a minor
unit. One column for the order's parts makes half of them impossible to store,
where six would need a constraint to say so, and nothing filters or sorts by
one; a line's are columns because the line is a row already. The revision is
there for the rollout: a replica of the release before takes an amendment's
total and leaves the column, and the buyer would read the parts of an order they
no longer have. Comparing the parts' sum with the total instead would miss a
product replaced by one of the same price at another rate. A backfill was
rejected because the BFF asks no service for what an event did not bring it, and
the list is left alone because its index carries every column the page reads
([ADR-329](ADR-329-the-buyers-order-detail-shows-what-was-ordered-the-unit-the-amount-to-authorise-and-when-it-was-packed-2488.md)).
**Consequences.** An order placed before this release shows its total alone
until an amendment, or until a `--reset` rebuild where its event is still in the
outbox window and was published with the parts; one amended by a replica of the
release before does too. The parts say nothing of what a refund gave back, which
`payment` does. The assistant's order tool returns the detail whole, so it can
answer what a charge was for, and the provider is shown the charges' kinds and
the tax rates with the amounts
([ADR-151](ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)).
ADR-337's statement that the buyer's read does not break the total down, and
ADR-339's that it does not yet, hold no longer. A receipt is a document of its
own and no part of this read.

**Amended by [ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
`OrderRepriced` writes the total and not the parts. Its own amounts are kept beside them, and the read lays them over
the breakdown. A placement that finds a confirmation's total replaces the parts alone, and the read shows them only
beside the total they came with.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
