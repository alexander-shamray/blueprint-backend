# Price hold: what its parts share

Read this before any plan of the series. It fixes the names and the protocol that more than one part uses, so that
sessions which never meet build the same thing. The design is
[`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), approved by the owner on
2026-12-28. Where the blueprint disagrees with either, the blueprint wins.

## The parts

This replaces the table of the first plan, which held four parts: the second is now two and the third four.

| Part | Issue | Plan | Holds | After |
|---|---|---|---|---|
| 1 | — | [`…-pr1-payment-attempts.md`](2026-12-28-price-hold-pr1-payment-attempts.md) | Payments: attempts (ADR-413) | merged, #3188 |
| 2a | #3190 | [`…-pr2a-contracts-and-bff.md`](2026-12-28-price-hold-pr2a-contracts-and-bff.md) | The contracts; `Web.Bff`; a refund that says it is an ended attempt's | 1 |
| 2b | #3191 | [`…-pr2b-notifications.md`](2026-12-28-price-hold-pr2b-notifications.md) | The two notices and the two cancellation reasons | 2a |
| 3a | #3192 | [`…-pr3a-rules-and-deadline.md`](2026-12-28-price-hold-pr3a-rules-and-deadline.md) | Ordering: the rules file and the stored deadline | 2a |
| 3b | #3193 | [`…-pr3b-repricing-and-proposal.md`](2026-12-28-price-hold-pr3b-repricing-and-proposal.md) | Ordering: compare, re-price, ask, answer | 2b, 3a |
| 3c | #3195 | [`…-pr3c-saga-hold.md`](2026-12-28-price-hold-pr3c-saga-hold.md) | The saga waits by the deadline and extends it; the metrics | 3b |
| 3d | #3196 | [`…-pr3d-saga-new-attempt.md`](2026-12-28-price-hold-pr3d-saga-new-attempt.md) | The saga ends an attempt, waits for the customer, starts another | 3c |
| 4 | #3197 | [`…-pr4-price-copy-lag.md`](2026-12-28-price-hold-pr4-price-copy-lag.md) | How late Ordering's prices are, and an alert | nothing |

`Ordering:PriceHold:Enabled` is `false` until an operator turns it on, which is after 3d has fully rolled out. Every
part leaves an order placed without a deadline exactly as it was, and its tests say so.

## Contracts

All in `Common.Contracts.Ordering.V2` unless said. Every event has the usual envelope. Part 2a adds them all but the
last.

| Contract | Members |
|---|---|
| `OrderPlaced` | gains optional `DateTimeOffset? PriceHeldUntil` and `DateTimeOffset? PriceLimit`; both or neither |
| `OrderPriceHoldExtended` | `OrderId`, `int Attempt`, `PriceHeldUntil` |
| `OrderPriceProposed` | `OrderId`, `ProposalId`, `int Attempt` (the attempt an acceptance starts), `HeldTotalAmount`, `TotalAmount`, `HeldAuthorisationAmount`, `AuthorisationAmount`, `Currency`, `ExpiresAt`, `IReadOnlyList<ProposedPrice> Lines` |
| `ProposedPrice` | `LineId`, `ProductId`, `HeldUnitPrice`, `UnitPrice`; changed lines only |
| `OrderPriceProposalClosed` | `OrderId`, `ProposalId`, `string Outcome` |
| `PriceProposalOutcomes` | `accepted`, `declined`, `unanswered`, `cancelled` |
| `OrderRepriced` (exists) | gains optional `Guid? ProposalId`, set where a proposal was accepted, and `decimal? PreviousTotalAmount` |
| `Ordering.V1.CancelReasons` | gains `price_declined`, `price_unanswered` |
| `Payments.V1.PaymentRefunded`, `PaymentRefundFailed` | gain optional `int? EndedAttempt` |
| `OrderPricesMoved` (part 3b) | `OrderId`, `int Attempt`; the held prices are no longer the current ones |

## Who does what in Ordering

**The aggregate decides and the saga waits.** The aggregate owns the prices, the deadline, the proposal and every
cancellation this feature makes. The saga owns the timers and the talk with Payments. The saga learns each decision from
Ordering's own events, as it learns `OrderConfirmed` today.

`Order` stores, all null or defaulted for an order without a hold: `PriceHeldUntil`; `PriceWindow`, the order's own;
`PriceLimit`, `PlacedAt` plus `OverallLimit` as it stood; `PaymentAttempt`, 1. So a change of the rules reaches only
orders placed after it. `ConsentTimeout` is read when a proposal opens.

Commands, sent by the saga to `ordering-commands`, each a no-op on an order that is no longer awaiting its payment or is
on another attempt:

| Command | The aggregate then |
|---|---|
| `CheckHeldPrices(OrderId, Attempt)` | Nothing changed: extends the hold and raises `OrderPriceHoldExtended`. Changed: raises `OrderPricesMoved` |
| `RepriceOrder(OrderId, Attempt)`, the new attempt's number | Reads the prices again. Neither amount rose: applies them, `OrderRepriced`. Either rose: opens a proposal, `OrderPriceProposed` |
| `ExpirePriceWait(OrderId, Attempt)` | A proposal is open: closes it as `unanswered` and cancels as `price_unanswered`. None is: cancels as `payment_timeout` |

An acceptance applies the proposal and raises `OrderPriceProposalClosed` and `OrderRepriced`. A decline closes it and
cancels as `price_declined`.

**The time that is left**, one rule in one place, `PriceHoldTimes`:

| Wait | Ends at | Too short, so cancel as `payment_timeout` |
|---|---|---|
| Extension | the earlier of now + `PriceWindow` and `PriceLimit` | under 1 minute |
| Proposal | the earlier of now + `ConsentTimeout` and `PriceLimit` − 10 minutes | under 1 minute |
| New window | the earlier of now + `PriceWindow` and `PriceLimit` | under 10 minutes |

## The saga

```
AwaitingPayment --deadline--> CheckHeldPrices, stays
   OrderPriceHoldExtended --> re-arm, AuthorisePayment for the same attempt, stays
   OrderPricesMoved ------> EndPaymentAttempt --> EndingPayment
EndingPayment
   PaymentAuthorised -----> as in AwaitingPayment: the customer paid, the held price stands
   PaymentDeclined -------> Compensating
   PaymentAttemptEnded ---> RepriceOrder(attempt + 1) --> AwaitingPrice
   timer -----------------> Compensating, as a payment timeout today
AwaitingPrice
   OrderPriceProposed ----> re-arm for ExpiresAt, stays
   OrderRepriced ---------> AuthorisePayment(attempt + 1, its AuthorisationAmount) --> AwaitingPayment
   timer -----------------> ExpirePriceWait, stays
   OrderCancelled --------> Compensating, with no payment verdict owed
```

`OrderCancelled` leads to `Compensating` from each of these three; the later states keep what they do today,
`Confirmed`'s review among it. Until 3d merges, 3c sends `OrderPricesMoved` down today's payment-timeout path.

**The timers.** A message once armed always arrives (ADR-021). Three timers are therefore told apart by instant: the
payment timer, and 3d's `PaymentEndTimeout` and `PriceTimeout`. For a saga with a deadline each arming stores the
instant it ends at, one column a timer, and the message carries the same instant as `ArmedFor`. An expiry whose
`ArmedFor` is not its own timer's stored instant changes nothing, in whatever state it lands. The hold's deadline, the
backstops and the wait in `Compensating` are all armed this way. A payment expiry with no `ArmedFor` belongs to a saga
with no deadline and is taken as today. The stock, confirmation, release and despatch timers stay as they are. Every
way into `Compensating` with a payment verdict still owed arms the payment timer for `PaymentTimeoutDelay`.

**What arrives late.** An event with no transition in its state faults. So `OrderPriceHoldExtended`,
`OrderPricesMoved`, `OrderPriceProposed` and `OrderRepriced` are ignored in every state that has no row for them, and
discarded where the saga is gone. `StockReleased` may come before `OrderCancelled` (§9.6): in the two new states it
sets `CancellationObserved`, as in `AwaitingPayment`.

## Rules from ADR-413 that bind 3b, 3c and 3d

- `OrderRepriced` is published only after `PaymentAttemptEnded`. The aggregate cannot check it, so `RepriceOrder` is
  sent from that event alone.
- The amount of `AuthorisePayment` equals `OrderRepriced.AuthorisationAmount` exactly, or Payments faults.
- `PaymentAttemptEnded` may come about fifteen minutes late, or never where a person has to look. The saga bounds its
  wait.

## Decisions taken while planning

1. **An answer to a closed proposal is a 422**, not the 409 the design names. `OrderErrors.ProposalClosed` is a broken
   rule in this platform and the amendment's answer has the same status; the design yields to the blueprint. Two answers
   that race are still a 409, by the concurrency token.
2. **The proposal's expiry is the saga's timer.** A second timer beside it, as the amendment has, could disagree with
   it.
3. **Both new notices are always sent**, as the amendment notice is: the design says they follow its rules.
4. **The refund of late money still tells the customer** that money went back, because it did. Only `Web.Bff` stops
   counting it against the order.
5. **A price in another unit, or under the other tax rule, is not comparable.** Such a line keeps its held price, as one
   of a product no longer sold does.
