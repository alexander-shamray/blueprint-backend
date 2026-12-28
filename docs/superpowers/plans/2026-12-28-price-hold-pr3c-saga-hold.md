# Price hold part 3c: the saga waits by the deadline — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The saga waits for a payment until the order's own deadline, and where no price has changed it extends the
hold without disturbing a customer who is paying.

**Architecture:** One more meaning for the payment timer, no new state. The timer's message carries the deadline it was
armed for, so an old one is told from a live one. A changed price takes today's payment-timeout path until part 3d.

**Tech Stack:** .NET 10, MassTransit state machine, the delayed-exchange plugin, EF Core, OpenTelemetry metrics.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), sections 6 and 9.
**Read [`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first**: it owns the saga's diagram.

## Global Constraints

- Class **C+D**; part 3b is merged. One ADR.
- A saga with no deadline, every one in flight at the release included, follows today's path to the letter. New columns
  are nullable or defaulted.
- `Unschedule` recalls nothing (ADR-021): every message armed still arrives.
- The limit of ten messages an outbox delivery (`SagaOutboxDeliveryLimit`) holds.
- A new event on the saga's queue is skipped by a replica of the release before. The switch is off until every replica
  runs this, and the ADR says so.
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **The timer of the first window arrives after the hold was extended.** It must do nothing, on the real broker. Task 1.
- **The payment is authorised while the prices are being compared.** The order goes on. Task 2.
- **The check is never answered.** The order must not wait for ever. Task 2.
- **The customer cancels from an extended hold**: compensation takes its usual quarter of an hour, not what is left of
  the hold. Task 2.
- **An order that waits an hour** must not raise an alert made for one that is stuck. Task 3.

---

### Task 1: A timer armed for the deadline

**Files:**
- Modify: `src/Services/Ordering/Ordering.Infrastructure/Messaging/OrderFulfilmentSaga.cs`, `OrderFulfilmentState.cs`,
  `PaymentAuthorisationExpired` in `FulfilmentTimeouts.cs`; `Persistence/OrderFulfilmentStateConfiguration.cs`; the
  migration `AddSagaPriceHold`
- Test: `tests/Ordering.Application.Tests/OrderFulfilmentSagaPriceHoldTests.cs` over `OrderFulfilmentSagaHarness`;
  `tests/Ordering.Api.Tests/ScheduledPriceHoldTests.cs` beside `ScheduledStockTimeoutTests`

**Interfaces, produced:** `OrderFulfilmentState` gains `PriceHeldUntil`, `PriceLimit`, `PaymentAttempt` (1),
`PriceCheckPending` and `PaymentWaitEndsAt`. `PaymentAuthorisationExpired` gains optional `DateTimeOffset? ArmedFor`.
The series' *The timers* gives the rule; the limit and the deadline come from `OrderPlaced`.

- [ ] **Step 1: Prove what the package does.** A test on the real broker: arm, re-arm in the same state, and see which
  messages reach the saga and which token they carry. Confirm the overload of `Schedule` that takes a delay for each
  message on the pinned MassTransit version, from its documentation or source. Write both answers in the ADR.
- [ ] **Step 2: Write the failing tests.** `OrderPlaced` with a deadline arms the payment timer for it once stock is
  reserved, and one already past fires at once; without one the delay is `PaymentTimeoutDelay`. An expiry whose
  `ArmedFor` is not `PaymentWaitEndsAt` changes nothing, in `AwaitingPayment` and in `Compensating`; the one armed on
  entering `Compensating` ends that wait as today's does.
- [ ] **Step 3: See them fail, implement, see them pass. Commit** —
  `feat(ordering): the saga waits for a payment until the order's price is no longer held`

### Task 2: Compare and extend

**Files:**
- Modify: `OrderFulfilmentSaga.cs`, `Messaging/DependencyInjection.cs`, `deploy/compose/rabbitmq/definitions.json`,
  `Ordering.Application/Orders/GetSagaState/OrderFulfilmentProcess.cs`
- Test: `OrderFulfilmentSagaPriceHoldTests.cs`, `OrderFulfilmentSagaDefinitionTests.cs`,
  `MessagingRegistrationTests.cs`, `tests/Platform.IntegrationTests/Journey/SagaCoverageTests.cs` and one journey

- [ ] **Step 1: Write the failing tests**, all in `AwaitingPayment` with a deadline:

  | Event | Then |
  |---|---|
  | The deadline's expiry | `CheckHeldPrices`; the timer is armed again for `PaymentTimeoutDelay` or what is left to the limit, whichever is shorter, as a backstop |
  | `OrderPriceHoldExtended` | The new deadline is stored, the timer armed for it, and `AuthorisePayment` sent for the same attempt and amount |
  | The same event again | Nothing more than once |
  | The backstop's expiry | Today's payment timeout |
  | `OrderPricesMoved` | Today's payment timeout |
  | `PaymentAuthorised`, `PaymentDeclined`, check pending | As without a check |
  | `OrderCancelled` | `Compensating`, with the timer armed for `PaymentTimeoutDelay` |
  | `OrderPriceHoldExtended` or `OrderPricesMoved` in `AwaitingConfirmation`, `Compensating` or later | Ignored; discarded where the saga is gone |

- [ ] **Step 2: See them fail, implement, see them pass.** Every (state, event) pair that `SagaCoverageTests` lists is
  covered or named.
- [ ] **Step 3: The journey**: an order whose price does not move is extended twice and then paid, and is charged once.
- [ ] **Step 4: Delete `OrderPricesMoved`'s owed line. Commit** —
  `feat(ordering): a hold is extended while its price stands`

### Task 3: Alerts that knew one wait, and the metrics

**Files:**
- Modify: `Ordering.Infrastructure/Observability/FulfilmentProcessStats.cs`; Payments' `ReconciliationMetrics.Overdue`;
  `tools/game-day/scenarios/stuck_saga.py`; `docs/runbooks/stuck-saga.md`, `payment-pending.md`, `order-review.md`
- Modify: `Ordering.Application/Orders/OrderMetrics.cs`; create `Projections/PriceHoldMetricsProjection.cs`
- Test: `FulfilmentProcessStatsTests.cs`, `PaymentWaitTests.cs`, `OrderPriceHoldMetricsTests.cs`, the game-day suite

- [ ] **Step 1: The stuck limit.** `AwaitingPayment`'s follows the longer of the payment timeout and the configured
  `OverallLimit`, plus the hour it has. `StateEnteredAt` does not move on an extension, so the limit counts the whole
  wait.
- [ ] **Step 2: The pending alert.** `PaymentPendingOverdue` fires at an hour, which a healthy extended attempt can
  reach. Raise the threshold to two hours, with a test in `PaymentWaitTests` that it exceeds the default
  `OverallLimit` plus the compensation's waits, and amend the runbook's argument.
- [ ] **Step 3: The metrics**, on `AmendmentMetricsProjection`'s pattern, each fact counted once: `orders.price_holds`
  tagged `outcome`: `paid`, `extended`, `lowered`, `accepted`, `declined`, `unanswered`, `limit_reached`; and
  `orders.price_answer.duration`, seconds, over `ConsentBuckets`. *Paid* is a payment confirmed on an order that had a
  deadline. *Limit reached* is a `payment_timeout` of such an order. No tag names an order, customer or product. Add
  §13.3's rows; dashboard panels, and no alert.
- [ ] **Step 4: Commit** — `feat(ordering): price holds are counted by how they ended`

### Task 4: The ADR and the chapter

- [ ] **Step 1: Write the ADR** (amends ADR-021 on its volume rule and on reading an expiry's own instant, and ADR-128).
- [ ] **Step 2: Amend §9's saga**: diagram, waits table, state columns, the buyer-status table, and Appendix E's E.5.3
  and E.1.1, whose Ordering *Consumes* cell gains `OrderPriceHoldExtended` and `OrderPricesMoved`.
- [ ] **Step 3: Run what `docs/harness-local.md` *Ship checks* names for class C, the Ordering and Payments suites,
  `Platform.IntegrationTests` and the game-day suite.** Expected: pass.
- [ ] **Step 4: Commit** — `docs(ordering): the saga's wait for a payment follows the order's own deadline`
