# Price hold PR 1: payment attempts — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Payments can end an order's unpaid payment, promise that nothing is held for it, and take a second attempt
at a new amount.

**Architecture:** An attempt is an ordinary `PaymentIntent` of the order's first payment, numbered below zero in the
existing `Sequence`. A new command ends an attempt in up to two units of work with the provider asked between them,
as `StartPaymentCommand` is built. A new Ordering event gives Payments the re-priced amount.

**Tech Stack:** .NET 10, EF Core migrations, Dapper, MassTransit on RabbitMQ, xUnit, Shouldly, WireMock simulator.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), section 7
(*Payments*, *Contracts*), section 8 and step 1 of section 10.

## The series

Each part is one pull request, and its plan is written when the one before has merged, so it cites the code as it
then is.

| Part | Holds | Depends on |
|---|---|---|
| **1, this plan** | Payment attempts and the contracts Payments accepts and answers with | — |
| 2 | `Web.Bff` and Notifications: the re-priced order, the open price proposal, the second payment action | 1 |
| 3 | Ordering: the rules file, the hold, the price proposal, the saga's two states, the customer's routes. Ships off | 1, 2 |
| 4 | The freshness metric of `ordering.ProductPrices` and its alert | nothing |

Until part 3 is on, nothing sends the new command or event, so this part changes no order's behaviour.

## Global Constraints

- `docs/change-locality.md` class C: Payments and the contracts, their tests, one new ADR, the one chapter section it
  amends. `docs/personal-data.md` is class D and goes in its own pull request.
- `docs/style-guide.md`: 120 columns, British spelling; a comment says why, cites its owner and is at most five
  lines. `.cs` files are CRLF with no BOM. Warnings are errors, and `#pragma` is not used.
- Every change to `Common.Contracts` is additive. An absent `Attempt` means 1.
- A money command carries no subject (ADR-028).
- *Ended* is a promise that no money is held and none can be taken without going back (spec, section 7).
- A payment action's value is on no broker message, log line, metric or exception.
- The first attempt keeps every key and refund id it has today.
- The ADR takes the next free number at commit time (ADR-412 is the last on `main` at `028dd1720`). Check again
  before the pull request opens and before it merges.

## Decisions this plan makes

1. **An attempt is a number below zero in `Sequence`.** Attempt 1 is 0, attempt 2 is -1, attempt *n* is 1 - *n*.
   Supplements keep the numbers above zero, so `IsSupplement` stays `Sequence > 0`. A third key column was the
   alternative: it rekeys `PaymentIntents` and `Refunds`, and a replica of the release before would then find two
   rows where it reads one. No wire contract carries a number below zero: each carries `Attempt`.
2. **No new "already authorised" message.** An attempt found paid publishes `PaymentAuthorised`, or has already, and
   the saga hears that. Only *ended* needs an event. The end command then changes nothing.
3. **An ended attempt's intent is `Cancelled` with the reason `repriced`.** The code that undoes a payment ended while
   its provider was being asked, and that returns late money, then applies unchanged. It publishes no
   `PaymentDeclined`, which would cancel the order.
4. **The end of an attempt whose order Payments has not heard of waits**, as an authorisation does. The order's
   placement is on its way.
5. **An attempt opens only when the one before has ended and is settled.** Otherwise the command waits on the
   redelivery ladder. This holds "one live attempt" in Payments, whatever a sender does.

## Files

| File | Change |
|---|---|
| `src/BuildingBlocks/Common.Contracts/Payments/V1/Commands.cs` | `AuthorisePayment.Attempt`; `EndPaymentAttempt` |
| `src/BuildingBlocks/Common.Contracts/Payments/V1/PaymentEvents.cs` | `PaymentAttemptEnded`; `PaymentActionRequired.Attempt` |
| `src/BuildingBlocks/Common.Contracts/Ordering/V2/OrderRepriced.cs` | New |
| `Payments.Domain/Intents/PaymentIntentId.cs`, `PaymentIntent.cs`, `DeclineReasons.cs`, `Events/` | Attempts and their end |
| `Payments.Application/Orders/PaymentOrderRecord.cs`, `IPaymentOrderStore.cs` | The current and the ended attempt |
| `Payments.Application/Orders/RecordOrderRepriced/` | New: command, handler, event handler |
| `Payments.Application/Intents/EndAttempt/` | New: command, handler, the unit's command and handler |
| `Payments.Infrastructure/Persistence/SqlPaymentOrderStore.cs`, a migration | Three columns on `payments.PaymentOrders` |
| `Payments.Infrastructure/Messaging/CommandMappers.cs`, `DependencyInjection.cs` | One mapper, two consumers |
| `deploy/compose/rabbitmq/definitions.json` | The new exchanges |

Paths beginning `Payments.` are under `src/Services/Payments/`.

## Review Focus

- **The customer paid at the bank and the notification is late.** The end command must find the money and keep the
  order at the old price. Task 4.
- **Payments dies between ending an attempt and hearing the provider's answer to its Start.** The answer must still
  come, and only once nothing is held. Task 5.
- **Money arrives for attempt 1 after attempt 2 is authorised.** It goes back, raises no review, and attempt 2 stays.
  Task 5.
- **An operator refunds, or a despatch captures, a re-priced order.** Both must act on the live attempt and not on
  attempt 1. Task 3.
- **The order is cancelled after its re-pricing.** The live attempt is released and one `PaymentDeclined` is
  published. Task 3.

---

### Task 1: An attempt in the domain

**Files:**
- Modify: `Payments.Domain/Intents/PaymentIntentId.cs`, `PaymentIntent.cs`, `DeclineReasons.cs`
- Modify: `Payments.Domain/Intents/Events/PaymentIntentEvents.cs`, which holds the intent's events
- Modify: `Payments.Domain/Refunds/Refund.cs:73`, `Payments.Application/Refunds/RefundIds.cs`
- Test: `tests/Payments.Domain.Tests/PaymentAttemptTests.cs`; `SupplementTests.cs`, whose
  `A_sequence_below_zero_is_a_callers_defect` states the rule decision 1 replaces and is deleted

**Interfaces, produced:**

```csharp
// PaymentIntentId
public static PaymentIntentId First(OrderId order, int attempt = 1);   // DomainException below 1
public int Attempt { get; }        // 1 - Sequence for the first payment, 1 for a supplement
public bool IsSupplement { get; }  // Sequence > 0, as now
// Key: the bare order for Sequence 0; "{order}-{n}" for a supplement; "{order}-a{attempt}" from attempt 2

// DeclineReasons
public const string Repriced = "repriced";

// PaymentIntent
public bool IsEndedAttempt { get; }   // Cancelled with the reason Repriced
public static PaymentIntent NeverOpened(
    PaymentIntentId id, decimal amount, string currency, string channel, DateTimeOffset now);
public bool EndAttempt(DateTimeOffset now, bool settled);
public bool SettleEndedAttempt(DateTimeOffset now);
public bool RecordSettledReference(string reference, DateTimeOffset now);   // gains now

public sealed record PaymentAttemptEndedDomainEvent(OrderId OrderId, int Attempt, DateTimeOffset OccurredAt)
    : IDomainEvent;
```

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void The_first_attempt_keeps_the_orders_key_and_a_later_one_has_its_own()
{
    PaymentIntentId.First(_order).ShouldBe(new PaymentIntentId(_order, 0));
    PaymentIntentId.First(_order).Key.ShouldBe(_order.Value.ToString());

    PaymentIntentId second = PaymentIntentId.First(_order, 2);
    second.Sequence.ShouldBe(-1);
    second.Attempt.ShouldBe(2);
    second.IsSupplement.ShouldBeFalse();
    second.Key.ShouldBe($"{_order.Value}-a2");

    Should.Throw<DomainException>(() => PaymentIntentId.First(_order, 0));
}

[Fact]
public void An_attempt_ended_with_its_payment_voided_says_so_at_once_and_declines_nothing()
{
    PaymentIntent intent = Waiting();   // Open, then RequireAction("psp_1", …), events cleared

    intent.EndAttempt(Now, settled: true).ShouldBeTrue();

    intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
    intent.IsEndedAttempt.ShouldBeTrue();
    intent.Action.ShouldBeNull();
    intent.NextCheckAt.ShouldNotBeNull("the customer may still pay what the provider holds");
    intent.DomainEvents.ShouldHaveSingleItem().ShouldBe(new PaymentAttemptEndedDomainEvent(_order, 1, Now));
}

[Fact]
public void An_attempt_ended_while_its_provider_is_asked_says_nothing_until_that_is_settled()
{
    PaymentIntent intent = Open();
    intent.EndAttempt(Now, settled: false).ShouldBeTrue();
    intent.DomainEvents.ShouldBeEmpty();

    intent.RecordSettledReference("psp_1", Now).ShouldBeTrue();

    intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    intent.SettleEndedAttempt(Now).ShouldBeFalse("it is answered once");
}

[Fact]
public void Money_reported_for_an_ended_attempt_is_owed_back_and_raises_no_review()
{
    PaymentIntent intent = Waiting();
    intent.EndAttempt(Now, settled: true);
    intent.ClearDomainEvents();

    intent.ReportPaidAfterCancellation(Now).ShouldBeTrue();

    intent.OwesReturn.ShouldBeTrue();
    intent.DomainEvents.ShouldBeEmpty("the order goes on, so the review's reason would be false");
}

[Fact]
public void An_attempt_that_never_opened_is_ended_and_leaves_nothing_to_check()
{
    PaymentIntent intent = PaymentIntent.NeverOpened(PaymentIntentId.First(_order), 5m, "EUR", "default", Now);

    intent.IsEndedAttempt.ShouldBeTrue();
    intent.NextCheckAt.ShouldBeNull();
    intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
}
```

  Also: `EndAttempt` on an `Authorised`, a `Captured`, a `Declined` and an `OnDelivery` intent returns false and raises
  nothing (a theory); `EndAttempt` on a supplement throws `DomainException`; `Cancel` still raises
  `PaymentDeclinedDomainEvent` for attempt 2, whose `Sequence` is -1. In `PaymentAttemptTests` as well:
  `Refund.Voided` of an authorised attempt 2 does not take the order's own id, which attempt 1 may have.

- [ ] **Step 2: Run them and see them fail**

  Run: `dotnet test tests/Payments.Domain.Tests/Payments.Domain.Tests.csproj`
  Expected: the build fails on `First` with two arguments and on `EndAttempt`.

- [ ] **Step 3: Implement the interfaces above**

  `SettleEndedAttempt` acts only on an ended attempt with no reference whose check is still owed: it clears
  `NextCheckAt` and raises the event. `RecordSettledReference` raises it too when the intent is an ended attempt.
  `Refund.cs:73` and the three methods of `RefundIds` test `Sequence == 0`, not `!IsSupplement`, so each later attempt
  has refund ids made of its own `RefundIdKey`.

- [ ] **Step 4: Run them and see them pass**

  Run the same command, then `dotnet test tests/Payments.Application.Tests/Payments.Application.Tests.csproj`.
  Expected: both pass.

- [ ] **Step 5: Commit** — `feat(payments): an order's first payment may be attempted again under a key of its own`

### Task 2: The contracts and the re-priced order

**Files:**
- Modify: `src/BuildingBlocks/Common.Contracts/Payments/V1/Commands.cs` and `PaymentEvents.cs`
- Create: `src/BuildingBlocks/Common.Contracts/Ordering/V2/OrderRepriced.cs`
- Modify: `PaymentOrderRecord.cs`, `IPaymentOrderStore.cs`, `SqlPaymentOrderStore.cs`, the `PaymentOrders`
  configuration, `PaymentsIntegrationEventMapper.cs`
- Create: the migration `AddPaymentOrderAttempt`; `Payments.Application/Orders/RecordOrderRepriced/`
- Test: `tests/Payments.Api.Tests/PaymentOrderStoreTests.cs`, `tests/Payments.Application.Tests/PaymentAttemptTests.cs`,
  `PaymentsIntegrationEventMapperTests.cs`, `tests/Platform.IntegrationTests/Contracts/`

**Interfaces, produced:**

```csharp
// Common.Contracts.Payments.V1
// AuthorisePayment gains: public int? Attempt { get; init; }
public sealed record EndPaymentAttempt(Guid OrderId, int Attempt);
public sealed record PaymentAttemptEnded : IIntegrationEvent { /* envelope */ Guid OrderId; int Attempt; }
// PaymentActionRequired gains: public int? Attempt { get; init; }  — absent for attempt 1

// Common.Contracts.Ordering.V2.OrderRepriced : IIntegrationEvent — envelope, then all required:
//   Guid OrderId; int Attempt (2 or more); decimal TotalAmount, AuthorisationAmount, SubtotalAmount, DiscountAmount,
//   ChargesAmount, TaxAmount; string Currency; DateTimeOffset PriceHeldUntil; IReadOnlyList<RepricedLine> Lines
public sealed record RepricedLine(
    Guid LineId, Guid ProductId, decimal UnitPrice, decimal DiscountAmount, decimal TaxAmount);

// IPaymentOrderStore; the caller holds the lock
Task RecordRepricedAsync(
    OrderId id, int attempt, decimal total, decimal authorisationAmount, string currency, CancellationToken ct);
Task RecordAttemptEndedAsync(OrderId id, int attempt, DateTimeOffset endedAt, CancellationToken ct);

// PaymentOrderRecord
public int Attempt { get; init; } = 1;
public int? EndedAttempt { get; init; }
public DateTimeOffset? AttemptEndedAt { get; init; }
public PaymentIntentId Current(PaymentIntentId payment);  // Sequence 0 becomes the current attempt; others unchanged
// EndedBecause(payment): OrderCancelled first, then Repriced for a first payment whose Attempt <= EndedAttempt

public sealed record RecordOrderRepricedCommand(
    Guid OrderId, int Attempt, decimal TotalAmount, decimal AuthorisationAmount, string Currency) : ICommand<Result>;
```

- [ ] **Step 1: Write the failing store tests**, in `PaymentOrderStoreTests`' own style, over the real engine:
  - `A_repricing_replaces_both_amounts_and_the_attempt`: placed at 40/45, re-priced to 50/56 for attempt 2; the locked
    record reads 50, 56, attempt 2.
  - `A_repricing_already_passed_changes_nothing`: attempt 3 at 60, then attempt 2 at 50 arrives; it still reads 60, 3.
  - `A_placement_after_its_repricing_keeps_the_new_amounts`: re-priced first, placed at 40/45 after; it reads 50, 56,
    attempt 2, with the placement's customer and `PlacedAt`.
  - `The_highest_ended_attempt_stands`: 2 ended, then 1; it reads 2 with the instant of 2.
  - `A_row_of_the_shape_before_is_on_its_first_attempt`: a row inserted without the new columns reads attempt 1.

- [ ] **Step 2: Write the failing record, handler and mapper tests**
  - `Current(First(order))` on a record at attempt 3 is `First(order, 3)`, and a supplement is itself.
  - `EndedBecause` with `EndedAttempt` 1 answers `repriced` for attempt 1, null for attempt 2 and for a supplement,
    and `order_cancelled` for all three once cancelled.
  - `OrderRepriced` reaches the store under the lock, by its handler. The mapper sends `PaymentAttemptEndedDomainEvent`
    out as `PaymentAttemptEnded`; attempt 2's `PaymentActionRequired` carries `Attempt` 2 and no `Sequence`; and no
    contract the mapper builds carries a sequence below zero.

- [ ] **Step 3: Run them and see them fail**

  Run: `dotnet test tests/Payments.Application.Tests/Payments.Application.Tests.csproj`
  Expected: the build fails on `RecordRepricedAsync`.

- [ ] **Step 4: Implement**

  Columns on `payments.PaymentOrders`: `Attempt int NOT NULL DEFAULT 1`, `EndedAttempt int NULL`,
  `AttemptEndedAt datetimeoffset NULL`. `RepricedSql` updates only where `Attempt < @Attempt` and inserts where there is
  no row; `PlacedSql` keeps both amounts where `Attempt > 1`, as it keeps the total where `Revision` is set. The
  mapper's `Optional` answers null for any sequence not above zero. Extend `LockingOrderStore` in `PaymentFakes.cs` to
  match. Generate the migration with `dotnet ef`, as `CLAUDE.md` shows for Catalog, and strip its BOM if one is left.

- [ ] **Step 5: Regenerate the contract shapes and run the contract suite**

  Add samples for the new contracts under `tests/Platform.IntegrationTests/Contracts/Payments` and `Ordering`,
  regenerate both `contract-shapes.json` files as `ContractShapeTests` says, then run
  `dotnet test tests/Platform.IntegrationTests/Platform.IntegrationTests.csproj` (needs Docker).
  Expected: pass, and the diff of the shapes only adds.

- [ ] **Step 6: Run both Payments suites**: `Payments.Application.Tests`, and `Payments.Api.Tests` with
  `--filter "FullyQualifiedName~PaymentOrderStoreTests"`. Expected: pass.

- [ ] **Step 7: Commit** — `feat(payments): Payments keeps a re-priced order's amounts and which attempt they are for`

### Task 3: Opening an attempt, and acting on the live one

**Files:**
- Modify: `OpenPaymentHandler.cs`, `AuthorisePaymentCommand.cs`, `AuthorisePaymentHandler.cs`, `CommandMappers.cs`
- Modify: `TakeCaptureHandler.cs`, `RefundPaymentHandler.cs`, `RecordOrderCancelledHandler.cs`,
  `GetPaymentActionHandler.cs`, `GetPaymentHandler.cs`, `PaymentView.cs`
- Test: `PaymentAttemptTests.cs` (application), `AuthorisePaymentMapperTests.cs`, `PaymentActionEndpointTests.cs`,
  `PaymentEndpointsTests.cs`

**Interfaces:**
- Consumes: Task 1's `First(order, attempt)` and `IsEndedAttempt`; Task 2's `Current`, `Attempt`, `EndedAttempt`.
- Produces: `AuthorisePaymentCommand(Guid OrderId, decimal Amount, string Currency, int Attempt = 1)`.

- [ ] **Step 1: Write the failing tests of `OpenPaymentHandler`**

  Set up the order as `SupplementaryPaymentTests` does. The rows are judged in this order, for a first payment:

  | Given | `AuthorisePayment` for | Expect |
  |---|---|---|
  | Attempt 1 ended, re-priced to 50/56 | attempt 1 at 45 | Acknowledged: no start, no new intent, no fault |
  | Attempt 1 is an ended attempt with no reference and a check owed | attempt 1 at 45 | A start with `Cancelled` true, so it is undone |
  | Attempt 1 ended, not yet re-priced | attempt 2 at 56 | `PaymentOrderNotYetKnownException` |
  | Attempt 1 not ended, re-priced | attempt 2 at 56 | `PaymentOrderNotYetKnownException` |
  | Attempt 1 ended, its check owed with no reference | attempt 2 at 56 | `PaymentOrderNotYetKnownException` |
  | Attempt 1 ended, re-priced to 50/56 | attempt 2 at 56 | Opened, key `start:{order}-a2`, amount 56 |
  | The same | attempt 2 at 45 | `PaymentMismatchException` |
  | The order cancelled | attempt 2 at 56 | A declined intent, `order_cancelled` |
  | Attempt 1 pending with a reference, nothing re-priced | attempt 1 at 45 again | Acknowledged, no second start |

- [ ] **Step 2: Write the failing tests of the live attempt**, each with attempt 1 ended and attempt 2 authorised at
  56 of a total of 50:
  - `A_despatch_captures_the_live_attempt`: one capture, key and reference of attempt 2, 50.
  - `A_refund_that_names_no_sequence_is_of_the_live_attempt`, after that capture.
  - `A_cancellation_releases_the_live_attempt_and_declines_the_order_once`, with attempt 2 pending: one void, one
    `PaymentDeclinedDomainEvent`, none from attempt 1.
  - In the API suite: `GET /v1/payments/{orderId}/action` answers attempt 2's action; between the re-pricing and the
    opening of attempt 2 it is 404. The operator's read shows attempt 2 as the payment and attempt 1 under a new
    member, `EarlierAttempts`.
  - `POST` of a refund and the action read refuse a `sequence` below zero as they refuse any bad value today; add the
    rule where there is none.

- [ ] **Step 3: Write the failing mapper tests**: an absent `Attempt` maps to 1, 2 maps to 2, and 0 or less is a
  `ContractMappingException`.

- [ ] **Step 4: Run and see them fail**: `dotnet test tests/Payments.Application.Tests/Payments.Application.Tests.csproj`

- [ ] **Step 5: Implement**

  Each handler that names the first payment resolves it with `record.Current(...)` after it has taken the lock. The
  action read does so in SQL, from the order's `Attempt` it already joins. The refund's id reservation check goes on
  reading attempt 1, whose row every order has. A resend that finds a live intent is unchanged, since the saga will
  resend on each extension (spec, section 6).

- [ ] **Step 6: Run both suites**, `Payments.Api.Tests` filtered to the two classes above. Expected: pass.

- [ ] **Step 7: Commit** — `feat(payments): a re-priced order opens, captures and refunds its live attempt`

### Task 4: Ending an attempt

**Files:**
- Create: `Payments.Application/Intents/EndAttempt/EndPaymentAttemptCommand.cs`, `EndPaymentAttemptHandler.cs`,
  `SettleAttemptCommand.cs`, `SettleAttemptHandler.cs`
- Modify: `CommandMappers.cs`, `Payments.Infrastructure/Messaging/DependencyInjection.cs`,
  `deploy/compose/rabbitmq/definitions.json`
- Test: `tests/Payments.Application.Tests/EndPaymentAttemptHandlerTests.cs`,
  `tests/Payments.Api.Tests/AttemptEndpointTests.cs`, `MessagingRegistrationTests.cs`

**Interfaces, produced:**

```csharp
/// Answers the bus; asks the provider with no unit open (ADR-235).
public sealed record EndPaymentAttemptCommand(Guid OrderId, int Attempt) : ICommand<Result>, ISpansUnitsOfWork;

/// One unit under the order's lock. Asked says the provider was asked and its answer applied.
public sealed record SettleAttemptCommand(PaymentIntentId Payment, bool Asked) : ICommand<Result<AttemptStep>>;

/// Reference and Channel are set only where the provider is to be asked first.
public sealed record AttemptStep(string? Channel, string? Reference);
```

- [ ] **Step 1: Write the failing tests**, one for each row, over the fakes:

  | The attempt is | Expect |
  |---|---|
  | Pending with a reference; provider says pending | One read, then one void with the attempt's key; `PaymentAttemptEnded` staged; `EndedAttempt` recorded |
  | The same; provider says authorised for the amount | No void, no *ended*; the intent is `Authorised` and raises `PaymentAuthorised`; `EndedAttempt` stays null |
  | The same; provider says captured | As above, `Captured` |
  | The same; provider says declined | `PaymentDeclined`, no *ended* |
  | The same; the void throws `PaymentProviderUnavailableException` | It leaves the handler, and nothing is recorded |
  | Pending, no reference | No provider call; ended and not settled; no *ended* yet |
  | Authorised, `Captured`, `OnDelivery` or `Declined` | Nothing changes |
  | No intent, order placed | A `NeverOpened` intent; *ended* |
  | No intent, order unknown | `PaymentOrderNotYetKnownException` |
  | Already ended | Nothing changes, no second *ended* |
  | The order is cancelled | Nothing changes; the cancellation has its own verdict |

- [ ] **Step 2: Run and see them fail**: `dotnet test tests/Payments.Application.Tests/Payments.Application.Tests.csproj`

- [ ] **Step 3: Implement**

  `EndPaymentAttemptHandler` dispatches `SettleAttemptCommand(payment, Asked: false)`. Where the step names a
  reference, it calls `GetAsync` on that channel, dispatches `ApplyProviderStatusCommand(payment, reference, answer,
  Closing: false)`, and dispatches `SettleAttemptCommand(payment, Asked: true)`. The second unit reads the intent
  again: whatever is still pending is voided inside the lock, as `PaymentEnding` voids, and ended. A payment taken
  between the read and the void makes the void throw, and the endpoint's retry asks again from the start.

- [ ] **Step 4: Bind it**

  `EndPaymentAttemptMapper` refuses an empty order and an attempt below 1. The command goes on `payments-commands`,
  beside `AuthorisePayment`, whose redeliveries it needs; `OrderRepriced` goes on `payments-amendment-events`. No
  release sends either yet, so neither needs a queue of its own (ADR-283). Add the exchanges and their `Fault--`
  names to `definitions.json` where the neighbours' are, then run
  `py -3.12 -m unittest discover -s deploy/compose/rabbitmq`. Expected: pass.

- [ ] **Step 5: Write the endpoint tests**, in `SupplementEndpointTests`' form, over the real broker and simulator:
  - `An_attempt_waiting_on_its_customer_is_voided_and_the_next_is_authorised_at_the_new_amount`: rows read
    `-1|Authorised|56.0000` and `0|Cancelled|45.0000`; start keys `start:{order}` and `start:{order}-a2`.
  - `An_attempt_its_customer_has_paid_is_kept`: the simulator reads the payment authorised and no notification was
    sent; one `PaymentAuthorised`, no `PaymentAttemptEnded`, no void.
  - `The_end_of_an_attempt_that_overtakes_its_opening_leaves_nothing_to_open`.
  - `An_end_redelivered_without_its_inbox_row_is_answered_once`.

- [ ] **Step 6: Run them**

  Run: `dotnet test tests/Payments.Api.Tests/Payments.Api.Tests.csproj --filter "FullyQualifiedName~AttemptEndpointTests|FullyQualifiedName~MessagingRegistrationTests|FullyQualifiedName~ConsumerCallRuleTests"`
  Expected: pass. `ConsumerCallRuleTests` may need the new consumer declared under ADR-070's exception.

- [ ] **Step 7: Commit** — `feat(payments): an unpaid attempt is ended only once its provider says it is unpaid`

### Task 5: The attempt ended in mid-call, and late money

**Files:**
- Modify: `ApplyStartResultHandler.cs`, `StartPaymentHandler.cs`, `ReconcilePaymentCommand.cs`,
  `ReconcilePaymentHandler.cs`, `Payments.Infrastructure/Reconciliation/ReconciliationClaims.cs`,
  `ReconciliationWorker.cs`
- Create: `Payments.Application/Intents/EndAttempt/SettleUnansweredAttemptCommand.cs` and its handler
- Test: `ApplyStartResultHandlerTests.cs`, `StartPaymentHandlerTests.cs`, `ReconcilePaymentHandlerTests.cs`,
  `tests/Payments.Worker.Tests/ReconciliationTests.cs`, `AttemptEndpointTests.cs`

**Interfaces:**
- Produces: `SettleUnansweredAttemptCommand(PaymentIntentId Payment) : ICommand<Result>`, a unit that calls
  `SettleEndedAttempt` once `AttemptEndedAt` is at least `StartInFlight`, one minute, in the past, and otherwise
  changes nothing. `ReconcilePaymentCommand` gains `string? EndedReason`, read from `DeclineReason` by the claim.

- [ ] **Step 1: Write the failing tests**
  - The answer to Start finds an ended attempt. Authorised or asking for the customer: voided, then
    `PaymentAttemptEnded`. Captured: refunded, then the same. Declined or on delivery: `PaymentAttemptEnded` and no
    provider call. A void that throws leaves no event.
  - The answer to Start finds an attempt the *order's cancellation* ended: exactly as today, no `PaymentAttemptEnded`.
  - `StartPaymentHandler` finds nothing held for an ended attempt: it dispatches `SettleUnansweredAttemptCommand`.
    Thirty seconds after the end nothing is said; at sixty-one the event is raised, once.
  - Late money for an ended attempt with attempt 2 authorised: attempt 1 is voided or refunded with the reason
    `repriced`, no `PaymentReportedAfterCancellation` is staged, and attempt 2 is unchanged.
  - A refund of late money that the provider declines is still logged as an error and counted `unreturned`.

- [ ] **Step 2: Write the failing race test** in `AttemptEndpointTests`, with `ProviderGateSeam.PauseNextStart`:
  attempt 1 is held in Start, `EndPaymentAttempt` is handled, and no `PaymentAttemptEnded` is staged; the gate is
  released, the payment is voided and the event is staged.

- [ ] **Step 3: Run and see them fail**: `dotnet test tests/Payments.Application.Tests/Payments.Application.Tests.csproj`

- [ ] **Step 4: Implement**

  One minute is above `ProviderHop.TotalRequestTimeout`, so a Start still in flight when the provider was read cannot
  land after the answer. Say so in the constant's comment and assert it in `Payments.Api.Tests`, which sees both
  projects.

- [ ] **Step 5: Run the four suites**, the integration ones filtered to the classes above. Expected: pass.

- [ ] **Step 6: Commit** — `feat(payments): an attempt ended while its provider is asked is answered once nothing is held`

### Task 6: The decision, the chapter and the whole suite

**Files:**
- Create: the ADR, by the `new-adr` skill
- Modify: `docs/backend-architecture/appendix-e-reference-domain.md`, the Payments rows of E.1.1, E.5.1 and E.5.2 and no
  other passage

- [ ] **Step 1: Write the ADR.** Its decision is decisions 1 to 5 above and the promise *ended* makes. It amends
  ADR-235 (one intent for an order), ADR-241 and ADR-255 (late money that raises no review), and ADR-372 (what
  `Sequence` numbers). Its *Why* names the rejected key column.
- [ ] **Step 2: Add the messages to the appendix rows**: `PaymentAttemptEnded` published, `EndPaymentAttempt` accepted,
  `OrderRepriced` consumed. `OrderRepriced` has no publisher until part 3, so its row says so.
- [ ] **Step 3: Run what `docs/harness-local.md` *Ship checks* names for class C**, then these, which share nothing and
  run at the same time: `dotnet test Platform.slnx --filter "Category!=Integration"`;
  `dotnet test tests/Payments.Api.Tests/Payments.Api.Tests.csproj`;
  `dotnet test tests/Payments.Worker.Tests/Payments.Worker.Tests.csproj`. Expected: all pass. Build once first, and
  pass `--no-build` to each, or they fight over the output.
- [ ] **Step 4: Commit** — `docs(payments): an order's payment may be ended and attempted again at a new price`
- [ ] **Step 5: Open the pull request** with the `pr` skill. Then open the class D pull request that adds the new
  contracts to `docs/personal-data.md`.
