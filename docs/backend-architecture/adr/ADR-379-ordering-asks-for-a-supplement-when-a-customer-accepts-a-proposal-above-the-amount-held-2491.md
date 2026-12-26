# ADR-379 — Ordering asks for a supplement when a customer accepts a proposal above the amount held (#2491), amending ADR-330, ADR-335 and ADR-372

**Decision.** An amendment that comes to more than the amount held is a
proposal, whatever else it changes, where
`Ordering:Amendment:SupplementaryPayments` is on. Off, which is how it ships, it
is refused as before.

1. **The acceptance** of such a proposal changes no line. The proposal becomes
   `AwaitingPayment`, keeps when it was accepted, and asks for what its total
   lacks under the next number of its order, which no later proposal takes
   again. `OrderAmendmentAccepted` carries the amount, the number and
   `SupplementExpiresAt`. Once it has committed, `SupplementRequest` arms a
   timer on `ordering-proposal-timers` and then sends
   `AuthoriseSupplementaryPayment`, both from the outbox's `Local` lane.
2. **The verdict** arrives on `ordering-supplement-events`, a queue no earlier
   release listens on
   ([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
   An authorisation applies the kept lines, adds the supplement to the amount
   held and publishes `OrderAmended` with `SupplementSequence`. A decline closes
   the proposal as `unpaid`, and so does the timer, `ConsentTimeout` after the
   acceptance.
3. **While it waits** the order takes no other amendment and is not packed. The
   packer may withdraw it, and a cancellation or a despatch closes it. Every end
   but its payment publishes `OrderAmendmentClosed` with the number, on which
   Payments gives back what it holds. A verdict that finds the proposal ended
   changes nothing.
4. **The buyer** sees the proposal until it ends, with
   `payment: {amount, sequence, expiresAt}` once they have accepted, and asks
   Payments' action read what to do under that sequence.
5. **The counters** §13.3 asks for are claimed in `ordering.OrderCountedFacts`,
   one row for each fact: `orders.amendments`, `orders.amended.ratio`,
   `orders.proposals`, `orders.proposals.consent.duration`,
   `orders.supplements` and `orders.packing.claims_lapsed`.

**Why.** This lifts the refusal
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)
kept for want of a second payment, and sends the command
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)
gave Payments. The payment comes after the consent, since nobody is charged for
what they have not agreed to, and before the change, since a packer who has cut
the cheese cannot wait for a card. The total is therefore never above the amount
held. The wait is counted afresh from the acceptance, or a customer who agreed
in the last second would have none in which to pay.

It is a switch and not only an order of deployment. A Payments replica of an
earlier release finds a payment by its order alone, and an Ordering replica of
one would accept a proposal above the amount held without asking for the money
and cannot read the two new states. The switch goes on once every Payments,
Ordering and `Web.Bff` replica runs its release, which is how
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
is held between them. Relying on the deployment alone was rejected, because a
rolling one runs both releases for its length.

A flag on `ordering.OrderSummaries`, as the other counters have, was rejected:
an order has any number of amendments, and a column holds one. A lapse of a
claim writes nothing
([ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)),
so it is counted when the order is next taken.
**Consequences.** An adopter who wants supplements has a setting to change, and
one who turns it off again leaves what already waits to end by itself. A
customer whose bank is slow is timed out, and a payment authorised after that is
given back, so they see a hold come and go. One setting is both waits. The order
stands still for up to twice `ConsentTimeout`, and a packer in a hurry
withdraws. A verdict whose row never leaves Payments' outbox closes a paid
proposal as `unpaid`, and the money goes back. A claim that lapsed on an order
nobody takes again is never counted, and refused amendments are not among
`orders.amendments`, since a refusal is a command's result and commits nothing.
The table of counted facts grows with the amendments and is kept, as the
summaries are. The migration down marks what waits, and what went unpaid, as
expired, so Payments is not told of the first and its operator's read is what
shows the money held.

**Amended by
[ADR-398](ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)**:
the amount held is no longer only raised. Once a payment is captured and the
order has been amended, it follows the total down, since Payments refunds what
comes off. A proposal put within the amount held may be above it by the time it
is accepted, and then asks for a supplement, the switch off or not.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
