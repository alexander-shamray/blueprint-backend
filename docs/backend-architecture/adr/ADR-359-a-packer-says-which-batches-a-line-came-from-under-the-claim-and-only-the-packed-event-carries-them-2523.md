# ADR-359 — A packer says which batches an order line came from, under the claim, and only the packed event carries them (#2523), amending ADR-330

**Decision.** `PUT /v1/packing/orders/{id}/lines/{lineId}/batches` states
every batch a line was taken from, each a code and a quantity in the line's
unit, in place of what was stated before; an empty list takes it back. It is
convergent, asks for the caller's claim as an amendment does and renews it, and
is accepted while the order is `Confirmed`, a proposal waiting or not. It is no
amendment: it moves no quantity, has no revision and raises nothing. A line
names a code once, compared as it was sent, and each quantity is above zero and
within the unit's places. Together they are at most the line's quantity and may
be less. `SetLineBatchesValidator.MaxBatches` bounds how many. An amendment that
leaves a line under what its batches add up to drops them. The packing order
read shows each line's `batches`, and `OrderPacked`'s line carries them, an
optional member of a live contract ([§9.2](../09-messaging.md)); no other event
does.
**Why.** An ERP keeps its own batches and has to be told which were sold, and
only the packer knows
([the ERP exchange design](../../superpowers/specs/2026-12-08-erp-exchange-design.md),
sections 4.3 and 5.6). This amends
[ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md),
under which a claim is renewed by taking it again or by an amendment: a packer
scanning batches is at work as much as one weighing. Writing the claim also
moves the order's row version, which a line's own column does not, so batches
and a packing sent at once are settled as two amendments are. A code is not
checked against Inventory, which Ordering does not ask and whose figures at an
external location may be behind the shelf. What a line says may fall short of
it, since a shelf may hold goods with no code, and a made-up batch would be
worse than none. Batches an amendment no longer leaves room for are dropped
rather than the amendment refused, because a picking service amends without
seeing them, and which of them went back nobody said.
**Consequences.** Inventory reads none of it: at a location it counts itself a
despatch still takes the earliest-expiring batch first
([ADR-318](ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)),
which may not be the one packed. A picking service has no command for batches. A
replica of the release before amends a line and leaves its batches as they were,
so an order amended during a rollout may be packed with batches that add up to
more than its line. After an amendment that drops them, the packer states them
again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
