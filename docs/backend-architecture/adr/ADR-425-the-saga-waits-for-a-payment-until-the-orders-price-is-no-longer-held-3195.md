# ADR-425 — The saga waits for a payment until the order's price is no longer held (#3195), amending ADR-021, ADR-025, ADR-028, ADR-128, ADR-256 and ADR-277

**Decision.** An order whose price is held is waited for until the hold ends and not for a fixed delay. While the price
stands the saga holds it for longer, and a customer who is paying notices nothing.

1. **The deadline is the wait.** The saga keeps `PriceHeldUntil` and `PriceLimit` from `OrderPlaced`, and arms
   `PaymentTimeout` for what is left to the first. One already past fires at once. An order with no deadline, every one
   in flight at the release included, waits `PaymentTimeoutDelay` as before.
2. **At the deadline it asks.** It sends `CheckHeldPrices`
   ([ADR-420](ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)),
   stays in `AwaitingPayment`, and arms the timer for `PaymentTimeoutDelay` or for what is left to `PriceLimit`,
   whichever is shorter. Where a cancellation was observed it compensates and does not ask.
3. **What it does with the answer.** `OrderPriceHoldExtended` moves the wait to the new deadline and sends
   `AuthorisePayment` again for the same attempt and amount. `OrderPricesMoved`, or no answer in time, ends the wait as
   a payment timeout does. An order whose limit leaves no time to extend cancels itself, and the saga takes that
   `OrderCancelled` as any other. A verdict that arrives meanwhile is taken as ever, and the late answer is ignored.
4. **An expiry says when it was armed for.** `PaymentAuthorisationExpired` carries `ArmedFor`, and one that is not the
   saga's `PaymentWaitEndsAt` changes nothing. It is a second guard. MassTransit's token is the first.
5. **Compensation keeps its length.** A cancellation arms the timer again for `PaymentTimeoutDelay` where the price is
   held, so it does not wait out what is left of the hold.
6. **Two limits follow the longest wait.** A saga in `AwaitingPayment` is stuck `FulfilmentProcessStats.Margin` past the
   longer of `PaymentTimeoutDelay` and `PriceHoldRules.OverallLimit`. A pending payment is overdue at two hours.

**Why.** The saga gave up on a payment after a delay that knew nothing of the price, so an order was cancelled under a
customer who was still paying at a price the shop still asked. Only the order knows its prices, so the saga asks it and
does not compare them itself.

A new state for the question was rejected. The payment is still awaited while the prices are compared, so every verdict
would have needed a second row that does the same.

The scheduler recalls nothing it is given
([ADR-021](ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)), so the timer of the first window arrives after the
hold has moved on. Over the real exchange, on the pinned MassTransit, each arming is given a token of its own, also
where the saga stays in its state, and a message whose token is not the stored one is discarded. That alone would do for
a message the scheduler delivers. One sent again by hand carries no token, and the instant is what stops it. The delay
of one message is the third argument of `Schedule`, a function of the saga, so no schedule had to be added.

The stuck limit follows `OverallLimit` with holds switched off too, since orders placed before the switch are still
waiting. Following the switch was rejected for that.

**Consequences.** Holds stay off until every replica of Ordering runs this. The answers arrive on the queue the replicas
share, and one of the release before has no handler for them: it skips the message, the saga never hears the answer, and
the order ends as a payment timeout. The switch is `priceHold.enabled`
([ADR-418](ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)),
and it also waits for the part that puts a changed price to the customer,
[#3196](https://github.com/alexander-shamray/blueprint-backend/issues/3196). Until then an order whose price moved, down
as well as up, is cancelled at the end of its hold.

The broker holds more messages that do nothing. Each extension arms the timer twice, once for the answer and once for
the new deadline, where an order used to arm it once or twice in all. The shortest window and the overall limit bound
how often, and each such message is minutes long.

A lost payment timer on an order with no held price is reported three quarters of an hour later than it was, and a
payment nobody ended an hour later. An operator who raises `OverallLimit` moves the first limit and not the second, so
the overdue alert may then fire on customers who are still deciding.

**Amends**
[ADR-021](ADR-021-saga-timeouts-are-scheduled-by-the-broker.md),
under which an order left one delayed message for each wait it entered and the token columns were never read back,
[ADR-025](ADR-025-a-saga-state-that-waits-on-two-services-finalises-on-neither-alone.md),
under which no instance was held past thirty minutes from `AuthorisePayment`,
[ADR-028](ADR-028-a-money-movement-command-carries-no-subject.md),
under which every order compensated before its payment command paged,
[ADR-128](ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md),
under which a configured delay was the whole of each wait,
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md),
whose overdue age was an hour, and
[ADR-277](ADR-277-a-process-answers-its-state-in-one-shape-and-one-gauge-says-how-long-past-its-limit-it-is-2527.md),
under which a state's limit came from its timers alone. Each is otherwise unchanged.

**Amended by [ADR-428](ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)**:
`OrderPricesMoved` has Payments end the attempt, and the order goes on at its new price. Only no answer ends the wait as
a payment timeout does. This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
