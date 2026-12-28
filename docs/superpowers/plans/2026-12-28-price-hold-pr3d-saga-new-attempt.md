# Price hold part 3d: end an attempt and start another — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Where a price changed while the customer was paying, the saga has the payment ended, waits for the customer if
the price rose, and starts a payment for the new amount.

**Architecture:** Two states join the saga, `EndingPayment` and `AwaitingPrice`, each with a timer. The aggregate takes
every decision; the saga waits, and talks to Payments.

**Tech Stack:** .NET 10, MassTransit state machine, EF Core, the journey harness.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), sections 6 to 8.
**Read [`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first**, its diagram and its *Rules from
ADR-413*, and then ADR-413.

## Global Constraints

- Class **C+D**; part 3c is merged. One ADR. This closes the series' code: its pull request closes #3196 and #3187.
- There is never more than one live payment for an order, and no order waits for ever.
- `RepriceOrder` is sent from `PaymentAttemptEnded` alone.
- `AuthorisePayment`'s amount is `OrderRepriced.AuthorisationAmount`, unrounded.
- `PaymentAuthorised` and `PaymentDeclined` name no attempt, so `EndingPayment` takes either as the answer.
- A replica of the release before throws `UnknownStateException` on a saga in a new state. The switch is turned on only
  once this has rolled out, and is turned off, and the orders in those states drained, before a roll-back.
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **The customer paid as the attempt was being ended**: the held price stands and nothing is asked. Task 1.
- **The customer cancels while Payments ends the attempt**: `PaymentAttemptEnded` then lands in `Compensating` and must
  settle the verdict owed, or the order waits out its timer. Task 1.
- **The customer cancels while deciding**: no payment verdict is owed, so compensation must not wait for one. Task 2.
- **A cancelled order whose stock release arrives before its `OrderCancelled`** (`CancellationObserved`) must never
  start another attempt. Task 2.
- **`PaymentAttemptEnded` after the saga gave up**: ignored where the saga is finished, never a fault. Task 1.

---

### Task 1: Ending the payment

**Files:**
- Modify: `src/Services/Ordering/Ordering.Infrastructure/Messaging/OrderFulfilmentSaga.cs`, `OrderFulfilmentState.cs`,
  `OrderFulfilmentTimeouts.cs`, `DependencyInjection.cs`, `Endpoints.cs`; the state's configuration and a migration
  for the new timers' tokens; `deploy/compose/rabbitmq/definitions.json`
- Test: `tests/Ordering.Application.Tests/OrderFulfilmentSagaRepricingTests.cs`, `OrderFulfilmentSagaDefinitionTests.cs`

**Interfaces, produced:** states `EndingPayment` and `AwaitingPrice`; schedules `PaymentEndTimeout` and
`PriceTimeout`; `OrderFulfilmentTimeouts.PaymentEndTimeoutDelay`, 15 minutes, cut to what is left to `PriceLimit` and
never below one. Each new timer has its token and its stored instant as columns.

- [ ] **Step 1: Write the failing tests.**

  | State | Event | Then |
  |---|---|---|
  | `AwaitingPayment` | `OrderPricesMoved` | `EndPaymentAttempt` for the current attempt; `EndingPayment` |
  | `EndingPayment` | `PaymentAuthorised` | `ConfirmOrder`, `AwaitingConfirmation`; no `RepriceOrder` |
  | | `PaymentDeclined` | `Compensating` as today |
  | | `PaymentAttemptEnded` for the attempt | the verdict is no longer owed; `RepriceOrder(attempt + 1)`; `AwaitingPrice` |
  | | `PaymentAttemptEnded` for an earlier one | nothing |
  | | the timer | `Compensating`, the verdict still owed, as a payment timeout; the payment timer armed for `PaymentTimeoutDelay` |
  | | `OrderCancelled` | `Compensating`, the verdict still owed; the payment timer armed for `PaymentTimeoutDelay` |
  | | `StockReleased` | `CancellationObserved` is set; stays |
  | `Compensating` | `PaymentAttemptEnded` | the verdict is settled |
  | | a late `PaymentEndTimeout` or `PriceTimeout` | nothing |
  | | `OrderPriceProposed`, `OrderRepriced` | ignored |
  | `Compensating` | `PaymentAuthorised` after an end that timed out | as today: released, reviewed |
  | none | `PaymentAttemptEnded` | ignored |

- [ ] **Step 2: See them fail, implement, see them pass.** Every armed timer still arrives: each new one is judged by
  the series' *The timers*.
- [ ] **Step 3: Commit with Task 2**: a saga that ends a payment has to have somewhere to go.

### Task 2: Waiting for the price, and the new payment

**Files:** the same, and `Ordering.Application/Orders/GetSagaState/OrderFulfilmentProcess.cs`,
`Ordering.Infrastructure/Observability/FulfilmentProcessStats.cs`

- [ ] **Step 1: Write the failing tests.**

  | State | Event | Then |
  |---|---|---|
  | `AwaitingPrice` | entered | `PriceTimeout` armed for what is left to `PriceLimit`, as a backstop |
  | | `OrderPriceProposed` | armed again for `ExpiresAt` |
  | | `OrderRepriced` | total, amount, attempt and deadline stored; `AuthorisePayment` with the attempt; the verdict owed again; the payment timer armed for the deadline; `AwaitingPayment` |
  | | the timer | `ExpirePriceWait`; stays, with one more backstop, after which it compensates |
  | | `OrderCancelled`, for any reason | `Compensating`; only the stock is waited for |
  | | an old payment timer | nothing |
  | | `StockReleased` | `CancellationObserved` is set; stays |
  | `AwaitingPayment`, attempt 2 | its deadline, unchanged prices | extended, as attempt 1 |
  | | its deadline, changed again | ended again, attempt 3 |
  | Any, `CancellationObserved` | `PaymentAttemptEnded` or `OrderRepriced` | no new attempt; compensated |

- [ ] **Step 2: See them fail, implement, see them pass.** Both new states get a stuck limit and an entry in
  `OrderFulfilmentProcess`, or nothing sees an order that stays there.
- [ ] **Step 3: Delete the last owed lines. Commit** —
  `feat(ordering): an order whose price changed is paid anew at the price its customer accepts`

### Task 3: The journeys

**Files:** `tests/Platform.IntegrationTests/Journey/`, with the switch on for these alone; `SagaCoverageTests.cs`

- [ ] **Step 1: One journey for each, through real services, the broker and the provider's simulator:**
  1. The price rose, the customer agreed: one payment held, at the new amount; the first released.
  2. The price fell: no question, a notice, one payment at the lower amount.
  3. The customer refused, and the customer did not answer: stock back, nothing held, the reason on the order and in the
     notice.
  4. The customer paid at the bank and Payments had not heard: the order goes on at the held price.
  5. Money for the first attempt lands while the second is authorised: it goes back, the order has no review, and the
     BFF shows no refund.
  6. The price moved again while the customer was thinking: they pay what they were shown.
  7. The customer cancels in each new state.
- [ ] **Step 2: Assert in each** that the simulator holds at most one live payment for the order at every step, and that
  every message delivered twice changes nothing.
- [ ] **Step 3: Commit** — `test(ordering): a changed price is followed from the shelf to the payment`

### Task 4: The runbooks, the ADR and turning it on

- [ ] **Step 1: Runbooks**: `stuck-saga.md` (both states, and `tools/game-day/scenarios/stuck_saga.py`),
  `order-review.md`, `payment-pending.md`, `error-queue.md` where they list states or waits.
- [ ] **Step 2: Write the ADR** (amends ADR-025 on the verdict owed and ADR-128 on the timeouts). It gives the order in
  which the switch is turned on and off, and what to do before a roll-back.
- [ ] **Step 3: Amend §9's diagram, waits, state and buyer-status tables, §3's and Appendix E's E.1.1 and E.5.3.**
- [ ] **Step 4: Check the design against the code**, section by section, and name in the pull request each line that the
  code does otherwise. Race by race, name the test for section 8.
- [ ] **Step 5: Run what `docs/harness-local.md` *Ship checks* names for class C, and every suite of Ordering, Payments,
  `Web.Bff`, Notifications and the platform.** Expected: pass.
- [ ] **Step 6: Commit** — `docs(ordering): how an order is priced again before it is paid, and how that is switched on`
