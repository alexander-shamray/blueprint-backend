# ADR-428 — An order whose price changed is paid anew once its first payment has ended (#3196), amending ADR-025, ADR-128, ADR-277 and ADR-425

**Decision.** An unpaid order whose price changed while it was held is no longer cancelled. The saga has Payments end
the payment under way, has the order take or propose its new price, and then starts a payment for the new amount. No
order has two payments that can both take money.

1. **`EndingPayment`.** On `OrderPricesMoved` the saga sends `EndPaymentAttempt` and waits for its answer.
   `PaymentAuthorised` means the customer paid first: the held price stands and the order goes on. `PaymentDeclined`
   ends the order, as it does in `AwaitingPayment`. `PaymentAttemptEnded` means that nothing is held
   ([ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)),
   and it alone lets the saga send `RepriceOrder` for the next attempt.
2. **`AwaitingPrice`.** `OrderPriceProposed` says that the customer is asked and until when. `OrderRepriced` says that
   the order has its new price: the saga keeps its amounts and deadline, and sends `AuthorisePayment` for that attempt.
   A price that has not come by the end of the wait is ended by `ExpirePriceWait`, on which the order decides, since the
   customer may have answered a moment before.
3. **Both waits are bounded.** `PaymentEndTimeoutDelay` bounds the first. It is cut to the order's `PriceLimit`, but
   never under a minute, which Payments needs to ask the provider. The second ends with the proposal, or at
   `PriceLimit` where there is none, and `PaymentTimeoutDelay` bounds the answer to `ExpirePriceWait`. Either running
   out ends the order as a payment timeout does. Each expiry says when it was armed for, as ADR-425 has it.
4. **What a cancellation finds.** In `EndingPayment` the verdict stays owed, and `Compensating` waits for it as for one
   out of `AwaitingPayment`. `PaymentAttemptEnded` discharges it as a decline does, but only for the attempt that is
   owed. In `AwaitingPrice` nothing is held, so only the stock is waited for.
5. **A verdict in `AwaitingPrice` faults.** Payments has said that nothing is held, so an authorisation after that is
   money nobody can account for, and the error queue is where a person sees it.
6. **Two more states have a limit.** `EndingPayment` is stuck `FulfilmentProcessStats.Margin` past its timer, and
   `AwaitingPrice` that far past `PriceHoldRules.OverallLimit` and `PaymentTimeoutDelay` together.

**Why.** [The price hold design](../../superpowers/specs/2026-12-28-price-hold-design.md) asks for it (its section 6).
Asking the customer first and ending the old payment on their yes was rejected: they could pay the old amount while they
read the new one. So was starting the new payment beside the old and voiding whichever lost, which holds the customer's
money twice.

One state for both waits was rejected too. What a cancellation has to wait for, and whether a verdict is expected or
impossible, differ between them, and a flag would have had to say which.

The customer is told of a price that rose only after the attempt has ended, so a slow provider shortens the time they
have to answer. The alternative is a question about a price they may already have paid.

**Consequences.** The hold can now be switched on, which is the operator's to do and stays off as shipped
([ADR-418](ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)).
The order of steps is:

1. The broker's permissions, as `deploy/compose/rabbitmq/definitions.json` states them: Ordering's account reads three
   more exchanges.
2. Every replica of Payments, Notifications, `Web.Bff` and Ordering on a release that has this
   ([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)).
3. The chart's `priceHold.enabled`.

**Switching it off is not enough for a roll-back.** Orders placed before the switch keep their deadlines and may still
change price. A release before this one does not know the two states, so an instance in either faults on every delivery
there. The hold is switched off, the held orders are waited out, and only then is Ordering rolled back.
[The stuck-saga runbook](../../runbooks/stuck-saga.md) has the query.

An order can end as `payment_timeout` though its customer was willing: where Payments could not end the attempt in time,
or the limit left too little to answer or to pay in.

**Amends**
[ADR-025](ADR-025-a-saga-state-that-waits-on-two-services-finalises-on-neither-alone.md),
under which only an authorisation, a decline or a timeout settled the verdict,
[ADR-128](ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md),
under which the saga had five delays and each wait one of them,
[ADR-277](ADR-277-a-process-answers-its-state-in-one-shape-and-one-gauge-says-how-long-past-its-limit-it-is-2527.md),
under which no state's limit was the sum of two waits, and
[ADR-425](ADR-425-the-saga-waits-for-a-payment-until-the-orders-price-is-no-longer-held-3195.md),
under which `OrderPricesMoved` ended the order. Each is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
