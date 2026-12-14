# ADR-352 — A pricing service holds what an order consumes from its placing until it is confirmed or cancelled (#2494), amending ADR-347 and ADR-348

**Decision.** Where
[ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)'s
pricing service prices an order, `PlaceOrder` asks it to **reserve** and not to
quote. [The protocol](../../protocols/pricing-v1.yaml)'s version 1 gains three
operations, each keyed by the order's id in its path: a reservation, which takes
a quote's body, gives a quote's answers and holds what the discounts consume; a
commit; and a release. `PlaceOrderPricing` makes the id before it asks, and the
order is placed under it.

Ordering keeps a row for each reservation in `ordering.PricingReservations`,
committed before the service is asked. The transaction that saves the order
marks its row kept, and refuses the order as `order.pricing_unavailable` where
the row has been given back first. `ReservationWorker` sends the commit once the
order is confirmed and the release once it is cancelled, at any stage until it
ships, and reads which from the order's status. A row no order kept is owed a
release: at once where the placement failed, and after
`ReservationLedger.AbandonedAfter` where nobody lived to say so. A call that is
not taken is made again on [§9.4](../09-messaging.md)'s backoff until
`ExternalPricingHop.GiveUpAge` has passed since it was first owed. Then it is
counted, `PricingReservationsGivenUp` fires, and
[its runbook](../../runbooks/pricing-reservation-unsettled.md) has a person
settle the row.

**Why.** Until now a code that may be used once had to be refused outright, or
two orders placed together would both have had it: a quote holds nothing, and no
call said that an order was placed.

[The design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md)
(its section 5.5) has the service free a reservation that nobody ends, after a
time the service states and the deployment sets above its payment window.
Ordering's own row replaces that. A service's clock cannot tell an order still
waiting for its payment from one that was never saved, so a time set too short
gives a code to a second order while the first is being paid for, and one set
safely long holds it for hours after a checkout that failed. The row tells the
two apart, and asks no timer of an adopter's connector. It is written before
the call because the answer is what gets lost: a reservation that timed out may
have been taken all the same.

What is owed is read from the order and not recorded by whatever moved it. An
order is confirmed and cancelled by the saga, by the customer and by staff, and
a path that forgot its line would hold a code for good. The
commit and the release have a client of their own, because a service that
refused them would otherwise open the circuit that the customers' prices go
through.

The operations join version 1, and a connector that lacks them is refused every
order. That would be a new version had one been deployed. None has, since no
deployment of this repository states a pricing service's address.

**Consequences.** Every order in that mode is reserved and ended, one without a
code included, since a service may take a customer's points unasked. So a
service that holds nothing still answers all three. It must also remember a
release that overtook its reservation, for as long as Ordering would go on
sending one.

A customer whose order is refused for its total, and who tries again at once,
can be told that their own code is used, until the worker has released it. The
failed placement wakes the worker, so the wait is a pass and not a tick; behind
a service that is down it is a backoff.

The worker runs only in `External`. A deployment that goes back to the built-in
rule leaves unsettled rows behind, so it first waits until the table holds
nothing but committed ones, and no release follows for one of those cancelled
later. A call that was given up is never made again by itself. Only an order
cancelled after its commit was given up is taken up again, for the release it is
then owed.

[ADR-348](ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)'s
hold names a revision that quotes as it places an order and reserves nothing. It
has to name this record's, which has no name on `main` until it is merged:
[#2805](https://github.com/alexander-shamray/blueprint-backend/issues/2805)
moves it, and no deployment states the address before that.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
