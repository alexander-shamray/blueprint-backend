# ADR-329 — The buyer's order detail shows what was ordered, the unit, the amount to authorise and when it was packed (#2488), amending ADR-051 and ADR-324

**Decision.** The buyer's order detail gains four members. Each line carries
its `unit` and its `orderedQuantity` beside the quantity it holds now, and the
order carries `authorisationAmount`, with its currency, and `packedAt`. The
list carries none of them. `OrderProjection` keeps them in
`bff.OrderLines.Unit` and `OrderedQuantity` and in
`bff.Orders.AuthorisationAmount` and `PackedAt`: a placement's and a
confirmation's line is ordered at its own quantity, an amendment's states
both, and only `OrderPlaced` carries the authorisation amount, which no
amendment moves
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)).
`Web.Bff` consumes `Ordering.V2.OrderPacked` for `PackedAt` alone, on
`bff-packing-events`, a queue no earlier release listens on, and not on
`bff-order-events`. The instant is written once, an order the row has no
customer for is created without one, and an order already erased is given no
row ([ADR-098](ADR-098-the-bff-remembers-the-id-of-an-order-it-erased.md)).
Packing is no member of the buyer's status and no step of the timeline.
`tools/bff-replay` sends each event to the queue that binds it, no longer to
`bff-order-events` alone, and a reset deletes both queues' inbox rows; it
still replays no `ProductRenamed`
([ADR-305](ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)).
Every column is nullable with no backfill: a line with no ordered quantity
reads its quantity while the order holds no revision and null once it does,
and a unit or an authorisation amount the row does not hold reads null. This
amends
[ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)'s list
of the events that feed the projection and
[ADR-324](ADR-324-the-bffs-order-view-takes-an-amended-orders-total-and-lines-at-its-revision-2488.md)'s
consequence that the view shows no ordered quantity. **Why.** Once an
amendment replaced a line's quantity, the buyer saw what was packed and could
not see that it differed from what they asked for, nor that the amount the
checkout quoted as "up to" still bounds the charge ([the measured-goods
design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.9). `OrderPacked` is published for every packed order, which with
the packing step off is every confirmed one
([ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)),
so on the shared queue an order packed while two releases ran could be skipped
by an older replica and never read as packed, the case
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)
gives a late consumer its own queue for. The event's total and lines are not
taken from it: the amendment at its revision already carries them, and a
second writer of the same facts would need the same rank. A `packed` status
was rejected because the vocabulary is closed and a client that does not know
a member cannot render the order
([E.6.10](../appendix-e-reference-domain.md#e610-the-buyers-order-read)). The
list is left alone because its index carries every column the page reads.
**Consequences.** The packings are not partitioned with the order's other
events
([ADR-177](ADR-177-the-bffs-order-events-run-one-order-at-a-time-in-the-host-1625.md)),
so one published with its confirmation may wait on the row's lock. An order
placed, amended or packed before this release shows nulls where its row cannot
say. Inside the outbox window a repair restores `packedAt`, and only a
`--reset` rebuild restores the rest, whose events the row already holds. An
order packed before its placement arrives holds an unowned row with no payment
or shipment fact, which the unattributed-order runbook's query now shows. With
the packing step off, `packedAt` is the confirmation's own instant and tells
the buyer nothing new.

**Amended by
[ADR-341](ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md)**:
the detail also carries `breakdown`, and each line its `discount`, `tax` and
`taxRate`, none of which the list carries.

**Amended by [ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
`OrderRepriced` carries the authorisation amount too, and a later attempt's replaces the placement's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
