# ADR-330 — Staff pack an order under a claim, on Ordering's own routes behind a permission of their own (#2488), amending ADR-314 and ADR-319

**Decision.** Ordering serves a packing workspace at `/v1/packing/orders`: a
queue of the `Confirmed` orders, oldest first, one order's lines, the claim and
its release, the amendment, and the packing
([E.6.16](../appendix-e-reference-domain.md#e616-the-packing-workspace)). Every
route requires `orders:fulfil`, which the gateway's `ordering-packing` route
asks for as well and no other route accepts. A packer claims an order before
changing it. `Order.StartPacking` records the packer's id and the instant on a
`Confirmed` order that nobody else holds, and taking a claim one already holds
renews it. A claim lapses `Ordering:Fulfilment:ClaimTimeout`, 30 minutes unless
set, after its holder last took it or last amended the order; the lapse is
read against the clock and nothing sweeps it. Packing the order, cancelling it
or releasing the claim clears both values. Over HTTP an amendment, a packing and
a release each ask whose claim it is, and a repeat the order has already applied
is answered before that question. A command off `ordering-commands` is asked
nothing and honours no claim. `MarkOrderPackedCommand` and `AmendOrderCommand`
carry a `CommandOrigin` for that, as `CancelOrderCommand` does
([§11.4](../11-identity-authorization.md)). An order that is not `Confirmed`
reads as 404. A claim is shown as `caller` or `another`, never by name, and no
packing read selects a customer, an address or a contact. A refused amendment
answers with the rule it broke.
**Why.** This amends
[ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)
and
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md),
which accept both commands from whoever packs the order and left no way for a
person to send one
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.10). The workspace is Ordering's and not the BFF's, because all it
shows and changes is the order, and an order must be seen as claimed the moment
it is. That is also why it reads `ordering.Orders`, through an index filtered to
the packing queue, and not `ordering.OrderSummaries`, which follows the order
and may be behind it. Without a claim two packers weigh one order twice, and
the second amendment undoes the first with neither told. Two who claim at once
are settled by the order's row version, the second answered 409. The claim is
the order's rather than a row of its own, so it commits with what it guards and
ends with the packing. It lapses because a packer who goes off shift releases
nothing, and an amendment renews it because weighing a long order outlasts any
fixed time. A permission of its own, because `orders:list` opens every
customer's orders and `orders:cancel` a customer's own action, and a packer
needs neither. A picking service has no subject to hold a claim with, and
what lets it send is the broker's grant on `ordering-commands`: a platform
service's, from its source
([ADR-036](ADR-036-the-broker-has-a-per-service-identity.md)), and not yet an
outside one's, whose account writes no such queue
([ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)).
**Consequences.** With the packing step off, every order is `Packed` as it is
confirmed, so the queue is empty and every claim is refused. A packer whose
claim lapsed and who was not followed by another takes it again and carries on;
where another took it, their work is the other's to finish. An adopter that
runs a picking service beside this workspace divides the orders between the
two, since a command off the queue passes over a claim. The packer's id stays
on the order until the claim is cleared, which `docs/personal-data.md` lists,
and a claim that lapses on an order nobody goes on to pack keeps it. The order
read gives a product's id and not its name, which Ordering does not hold.

**Amended by
[ADR-333](ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md)**:
Ordering holds each product's name, so a line of the order read gives it
beside the id, and the workspace has a product search.

**Amended by
[ADR-334](ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)**:
the workspace's amendment takes such products too, and the order read shows
what the customer said of them.

**Amended by
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)**:
while the customer is asked about an amendment the order is neither amended
nor packed, and whoever holds the claim may withdraw the question.

**Amended by
[ADR-338](ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)**:
a picking service sends to `ordering-picking-commands`, which an outside one's
account may be granted.

**Amended by
[ADR-359](ADR-359-a-packer-says-which-batches-a-line-came-from-under-the-claim-and-only-the-packed-event-carries-them-2523.md)**:
a packer also says which batches a line came from, which renews the claim as an
amendment does.

**Amended by
[ADR-374](ADR-374-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)**:
a claim found lapsed as the order is next taken raises an event, which
`orders.packing.claims_lapsed` counts.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
