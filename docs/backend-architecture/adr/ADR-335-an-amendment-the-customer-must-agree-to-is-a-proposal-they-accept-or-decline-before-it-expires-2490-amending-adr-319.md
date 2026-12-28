# ADR-335 — An amendment the customer must agree to is a proposal they accept or decline before it expires (#2490), amending ADR-319, ADR-330 and ADR-334

**Decision.** An amendment that puts a product on an order whose `substitution`
is `ask`, or that takes a line above both its upper bound and the quantity it
holds, is not applied. The order keeps it as a proposal in
`ordering.OrderAmendmentProposals`, under the amendment's own id: the lines it
would change, each at the price and under the line id it will take, the total,
and the instant it expires, `Ordering:Amendment:ConsentTimeout` after it was
made. Every other rule of
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)
and
[ADR-334](ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)
is judged when it is proposed: `refuse` still refuses a product, the total is
at most the amount held, and a line past its bound is at most
`OrderLimits.MaxQuantity`. While one is open the order takes no other
amendment and is not packed. The order's own customer, and nobody on their
behalf, accepts or declines it at
`POST /v1/orders/{id}/proposals/{proposalId}/accept` or `/decline`, behind
`orders:write`; an acceptance applies the kept lines and no others, as the
amendment it was. Whoever holds the claim withdraws it at
`DELETE /v1/packing/orders/{id}/proposals/{proposalId}`. A timer closes one
nobody answered, scheduled on the broker
([ADR-021](ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)) to
`ordering-proposal-timers` once the proposal has committed; an acceptance from
that instant on is refused whether or not the timer has come. A cancellation
closes it, and so does a despatch of an order still `Confirmed`. Ordering
publishes `OrderAmendmentProposed`, with every line as the order would hold
it; `OrderAmendmentAccepted`, beside the `OrderAmended` that carries the
change; and `OrderAmendmentClosed`, whose `Outcome` is `declined`, `expired`,
`withdrawn` or `cancelled`. `Web.Bff` consumes the three on
`bff-amendment-events`, a queue no earlier release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
keeps them in `bff.OrderProposals`, and shows the open one as `proposal` on
the buyer's order detail. The packing queue says which orders wait, and the
packing order read shows the last proposal and what became of it.
**Why.** This amends
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md),
whose amendment is refused above the bound,
[ADR-334](ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md),
whose `ask` refused as `refuse` does, and
[ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md),
whose workspace had nothing to wait for
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
sections 5.6 to 5.8). A customer who said `ask` was told they would be asked,
and nothing asked them, so a packer with the next product along in hand could
still only drop the line. The line past its bound is the other thing a
customer never agreed to, under any policy. One that an accepted proposal
already raised stays agreed to, so weighing it again below that asks nothing.
Every proposal is kept, because the row is the record of what was consented to
and when; columns on the order, overwritten by the next, would lose it. It
names no one, since only one person can answer. The price and the line ids are
fixed when it is made, so the customer accepts exactly what they were shown.
The order stands still meanwhile for the same reason, and a packer who cannot
wait withdraws. An acceptance changes the order and a decline does not, so the
order's row version settles only some races; the proposal's own state is a
concurrency token, and the later of two answers is a 409. The timer is sent
from the outbox's `Local` lane and not by the handler: the broker cannot take
part in the transaction, and a timer for a proposal that rolled back, or a
proposal whose timer was lost, are both worse than one armed a moment late.
The timer closes what it finds open without reading the clock again, since a
replica running behind the broker would otherwise leave it open for good. An
amendment still answers 204 either way, and the order read says which it was;
a body was rejected because `AmendOrder` also arrives on a queue, where
nothing reads one. The customer's answer lives on Ordering's routes and not in
the BFF, whose projection may not have seen the proposal's end.
**Consequences.** A proposal above the amount held is refused until the order
can take a second payment, which is
[#2491](https://github.com/alexander-shamray/blueprint-backend/issues/2491).
Nothing tells the customer that they were asked: they see it when they open
the order, so a client has to watch the detail, and a short timeout lapses
unseen. A picking service holds no claim, so it cannot withdraw what it
proposed and waits for the answer or the timer; and its `MarkOrderPacked`
meanwhile is refused and acknowledged, as any refused command is, so it sends
it again once the proposal has ended. The claim is not renewed by waiting, and
a proposal outlives it: another packer may take the order and withdraw. A
customer who accepts after the packer has gone changes the order for whoever
packs it next. During a rollout a replica of the release before does not know
a proposal is open and may amend or pack the order, so a service that proposes
waits until every replica runs this one; a picking service sees the same limit
for `added`. The broker holds one scheduled message for each proposal, beside
the saga's. The buyer's view shows a proposal as open until its end arrives,
which is why it carries `expiresAt` and the routes are what decide.

**Amended by [ADR-336](ADR-336-a-customer-is-told-that-an-amendment-waits-for-their-answer-by-a-notice-no-preference-switches-off-2738.md)**:
Notifications tells the customer that a proposal waits for them, so the order's
page is no longer the only place they learn of it. Nothing promises the notice
arrives before the proposal expires.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
`OrderAmendmentAccepted` may carry a supplement and its sequence, and
`OrderAmendmentClosed` the sequence of one no longer wanted, and Payments can
take the payment. A proposal above the amount held is still refused, until
Ordering asks for one.

**Amended by
[ADR-379](ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)**:
where its setting is on, an amendment above the amount held is a proposal too,
and one accepted waits for its payment before it is applied. It then ends as
`unpaid` if that is declined or late, and a packer may withdraw it meanwhile.

**Amended by
[ADR-420](ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)**:
a customer is also asked about a higher price on an order they have not paid for. That proposal is a kind of its own,
in a table of its own, and the saga's wait ends it rather than a timer.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
