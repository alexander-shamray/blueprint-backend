# Payments acquiring, PR 6: capture

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans to implement this plan task-by-task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Payments takes the money it holds: it captures an authorised
payment when the order's shipment is dispatched, or when an adopter sends
the amount, records `Captured`, publishes what came of it, and refunds a
captured payment whose order is cancelled afterwards.

**Architecture:** `PaymentIntent` gains a sixth status, `Captured`,
reached only from `Authorised`. One command, `CapturePaymentCommand`,
serves both triggers: it takes the order's lock, calls
`IPaymentProvider.CaptureAsync` inside the unit under the key
`capture:{OrderId}` and records the answer. A decline is recorded on the
intent once and published as `PaymentCaptureFailed`, which Ordering
consumes on `ordering-commands` and turns into a review, as ADR-241's
late payment is. A provider's own `captured` report moves an `Authorised`
intent through `ProviderVerdict`. A cancellation that finds the intent
`Captured` refunds the captured amount in its unit.

**Tech stack:** .NET 10, EF Core and Dapper on SQL Server, MassTransit on
RabbitMQ, the neutral provider protocol v2 against the WireMock
simulator, xUnit v3 on Microsoft.Testing.Platform with Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`
(sections 5, 6.1, 6.3, 8, 9, 11 and 12). The builder's rulings narrow it:
refund identity, partial refunds, `RefundPayment` and the admin refund
endpoint are the next pull request; a review is raised by an event
Ordering consumes, not by a send (ADR-241); one-step channels keep
ADR-234's and ADR-246's behaviour.

## Global constraints

- The blueprint is the specification: a chapter the code contradicts is
  amended in this pull request. The decision is ADR-257 (ADR-256 is a
  sibling branch's and is neither used nor cited). `docs/superpowers/`
  specs are not edited, and this plan is not edited after its commit.
- Prose wraps at 80 columns, code at 120, British spelling; `.cs` files
  are CRLF; a comment says why, cites its owner and runs five lines at
  most; a warning fails the build and `#pragma` is not the way out.
- Exact pins only; no new package is expected.
- Container tests are never skipped; a gate with a suite is tested and
  then run.
- A commit subject is `<type>(<scope>): <what changed, and where>`, the
  type one of `docs`, `feat`, `fix`, `chore`, `refactor`, `test`.
- Capture, void and refund are called inside the unit under the order's
  lock (spec section 3, ADR-070, ADR-218); every transition is guarded by
  the intent's status under that lock and answers whether it moved.
- A transient provider fault is never a decline: it throws, and the
  endpoint's retry and `ProviderChannelRedelivery` take it (ADR-247).
- The saga is not changed anywhere (spec section 5).
- §3.2 closes in both directions, and the messaging gate holds it: every
  contract this change publishes has a consumer bound in the same change.

## Review focus

1. A capture against a cancellation of one order: either the capture
   won and the cancellation refunded it, or the cancellation won, voided
   the authorisation and the capture is reported failed; never a capture
   of a voided authorisation recorded as `Captured`, never both a void
   and a refund (Task 7).
2. Two captures at once, the dispatch's and the command's: one call's
   answer recorded, one `PaymentCaptured` in the outbox, the second finds
   `Captured` and changes nothing (Task 7).
3. A `captured` notification against the capture's own unit: whichever
   commits first moves the intent, the other is a repeat, and one
   `PaymentCaptured` is published, never two (Task 7).
4. A capture the provider declines: recorded once, published once however
   many triggers follow, and never retried under the same key (Task 3).
5. A lower amount on a channel that cannot capture in part: refused with
   a stable code before any capture call (Task 3).
6. A refund of a captured payment the provider only accepts or declines:
   no `PaymentRefunded`, no `Refund` row, an error line (Task 5).
7. A gate that stops covering the newest surface: the contract shapes,
   the broker grants and the messaging gate each see the new names
   (Tasks 2 and 6).

---

### Task 1: the intent can be captured

**Files:**
- Modify: `src/Services/Payments/Payments.Domain/Intents/PaymentIntent.cs`,
  `PaymentIntentStatus.cs`, `Events/PaymentIntentEvents.cs`
- Modify: `src/Services/Payments/Payments.Domain/Refunds/Refund.cs`
- Test: `tests/Payments.Domain.Tests/PaymentIntentCaptureTests.cs` (new),
  `RefundTests.cs`

**Interfaces — produces:**
- `PaymentIntentStatus.Captured`.
- `decimal? PaymentIntent.CapturedAmount`, `DateTimeOffset?
  PaymentIntent.CapturedAt`, `DateTimeOffset?
  PaymentIntent.CaptureFailedAt`, `string?
  PaymentIntent.CaptureFailureReason`.
- `bool PaymentIntent.Capture(decimal amount, DateTimeOffset now)` —
  moves only from `Authorised`; throws `DomainException` for an amount
  below zero or above `Amount`; raises
  `PaymentCapturedDomainEvent(OrderId, Reference, Amount, Currency,
  OccurredAt)`.
- `bool PaymentIntent.RecordCaptureFailure(string reason, DateTimeOffset
  now)` — only while `Authorised` with no failure recorded; the status
  stays; raises `PaymentCaptureFailedDomainEvent(OrderId, Reason,
  OccurredAt)`.
- `Refund.Returned(PaymentIntent captured, DateTimeOffset now)` — only
  from `Captured`; the amount is `CapturedAmount`; raises
  `PaymentRefundedDomainEvent` as `Voided` does.

Rules the tests pin: `Capture` from every other status answers false and
raises nothing; a second `Capture` answers false; a capture after a
recorded failure still moves (the provider's report is the fact) and
keeps the failure's stamp; a second `RecordCaptureFailure` answers false;
a blank reason throws; `Refund.Voided` still refuses a captured intent
and `Refund.Returned` an authorised one.

- [ ] Write the tests; run `dotnet test --project
  tests/Payments.Domain.Tests`; expect red on the missing members.
- [ ] Implement; run; expect green.
- [ ] Commit `feat(payments): PaymentIntent.Capture moves an authorised
  intent to Captured, and records a capture its provider declined`.

### Task 2: the contracts

**Files:**
- Modify: `src/BuildingBlocks/Common.Contracts/Payments/V1/Commands.cs`
  (`CapturePayment(Guid OrderId, decimal Amount, string Currency)`),
  `PaymentEvents.cs` (`PaymentCaptured`: order id, reference, amount,
  currency; `PaymentCaptureFailed`: order id, reason),
  `Ordering/V1/Commands.cs` (`ReviewReasons.CaptureFailed =
  "capture_failed"`)
- Modify: `src/Services/Payments/Payments.Application/Integration/PaymentsIntegrationEventMapper.cs`
- Modify: `tests/Platform.IntegrationTests/Contracts/Payments/PaymentsContracts.cs`
  and `contract-shapes.json` (regenerated by the suite's own means, read
  `ContractShapeTests`), `tests/Payments.Application.Tests/PaymentsIntegrationEventMapperTests.cs`,
  `OutboxSerialisationTests.cs`
- Check: `docs/personal-data.md` and its gate (the new contracts carry an
  order id, a reference, money and a code: no payer)

- [ ] Write the mapper and serialisation tests for the two events; red.
- [ ] Add the contracts and the registry rows; regenerate the shapes;
  run `tests/Payments.Application.Tests` and the contract suites of
  `tests/Platform.IntegrationTests`; green.
- [ ] Commit `feat(contracts): Payments.V1 gains CapturePayment,
  PaymentCaptured and PaymentCaptureFailed`.

### Task 3: the capture command

**Files:**
- Create under `src/Services/Payments/Payments.Application/Intents/CapturePayment/`:
  `CapturePaymentCommand.cs`, `CapturePaymentHandler.cs`,
  `CaptureErrors.cs`, `ShipmentDispatchedHandler.cs`
- Modify: `tests/Payments.Application.Tests/PaymentFakes.cs`
  (`RecordingProvider.CaptureAsync` records and answers; capabilities
  settable)
- Test: `tests/Payments.Application.Tests/CapturePaymentHandlerTests.cs`

**Interfaces — produces:**
- `CapturePaymentCommand(Guid OrderId, decimal? Amount, string? Currency)
  : ICommand<Result>` — a null amount is the order's total, which is what
  a dispatch captures.
- `CaptureErrors`: stable codes `Payments.Capture.NoAuthorisation` (no
  intent, or one that is `Pending`, `Declined`, `Cancelled` or
  `Unreturned`), `Payments.Capture.AboveAuthorised`,
  `Payments.Capture.CurrencyMismatch`,
  `Payments.Capture.PartialUnsupported`; and the failure reason
  `authorisation_voided` of this service's own.

Behaviour of `CapturePaymentHandler`, in order, under
`IPaymentOrderStore.LockAsync`:
1. No intent, or a status with nothing to capture: the matching refusal,
   logged as a warning; no call.
2. `Captured`: success, nothing changes (the second trigger).
3. `Authorised` with a capture failure recorded: success, nothing
   changes and no call, since the key would replay the decline.
4. `Authorised` and the order's record cancelled: the cancellation voided
   the authorisation, so `RecordCaptureFailure(authorisation_voided)`;
   no call.
5. The amount is the command's, or the record's total; the currency, when
   given, is the intent's or the command is refused; above the authorised
   amount is refused.
6. A lower amount reads `CapabilitiesAsync` and is refused where
   `PartialCapture` is false, before any capture call.
7. `CaptureAsync(new CaptureRequest(order, reference, amount, currency))`:
   `Captured` → `intent.Capture`; `Declined` → `RecordCaptureFailure` with
   the provider's reason and an error line; a fault leaves the handler.

`ShipmentDispatchedHandler` dispatches the command with no amount.

- [ ] Write one test per numbered case, plus: the lock is taken before
  the intent is read; a provider fault throws and records nothing; the
  request carries the reference and the key `capture:{OrderId}`. Red.
- [ ] Implement; run `tests/Payments.Application.Tests`; green, the
  architecture suite included.
- [ ] Commit `feat(payments): CapturePaymentCommand captures an authorised
  payment under the order's lock`.

### Task 4: a provider's own report of a capture

**Files:**
- Modify: `src/Services/Payments/Payments.Application/Intents/ProviderVerdict.cs`
- Test: `tests/Payments.Application.Tests/ProviderVerdictTests.cs`,
  `ApplyNotificationHandlerTests.cs`

Rules, each an arm with its test:
- `captured` for an `Authorised` intent whose order is cancelled stays
  `late` (ADR-245), unchanged and first.
- `captured` for an `Authorised` intent otherwise: the reported currency
  is the intent's and the amount is above zero and at most the authorised
  amount, compared at the currency's exponent, or it is `mismatch`;
  then `intent.Capture(reported amount)` and `applied`.
- `captured` or `authorised` for a `Captured` intent: `repeat`.
- `captured` for `Pending`, `Declined` and `Unreturned`: `unapplied`, as
  before (one-step by report is still owed).
- `declined` for a `Captured` intent: `conflict`.

The reconciliation loop claims nothing new: `ReconciliationClaims` and
`ApplyProviderStatusHandler` are not changed, and a test pins that an
answer for a `Captured` intent is `stale` and ends its check.

- [ ] Write the tests; red on the arms. Implement; green.
- [ ] Commit `feat(payments): ProviderVerdict moves an authorised intent
  to Captured on its provider's report`.

### Task 5: a cancellation after capture refunds

**Files:**
- Modify: `src/Services/Payments/Payments.Application/Provider/RefundRequest.cs`
  (`CancellationRefundId(Guid orderId)`, a third mask),
  `Orders/RecordOrderCancelled/RecordOrderCancelledHandler.cs`
- Test: `tests/Payments.Application.Tests/RecordOrderCancelledHandlerTests.cs`,
  a mask test beside the existing ones

Behaviour: a `Captured` intent with no `Refund` row is refunded for
`CapturedAmount` under `CancellationRefundId`, reason
`DeclineReasons.OrderCancelled`. `Succeeded` adds `Refund.Returned` and so
publishes `PaymentRefunded`. `Accepted` and `Declined` add nothing and
publish nothing: an error line names the order, the reference and which
of the two it was, and the message is acknowledged. A fault throws.

- [ ] Write the tests (succeeded; accepted; declined; a redelivery after
  a row exists calls nobody; the three ids differ for one order). Red.
- [ ] Implement; green.
- [ ] Commit `feat(payments): RecordOrderCancelledHandler refunds a
  captured payment`.

### Task 6: persistence, the bus, the read, the other services

**Files:**
- Modify: `Payments.Infrastructure/Persistence/PaymentIntentConfiguration.cs`;
  create migration `AddIntentCapture` (the command in `CLAUDE.md` with
  Payments' projects), put into the house form of its neighbours; add it
  to `tests/Payments.Api.Tests/DatabaseSmokeTests.cs`
- Modify: `Payments.Infrastructure/Messaging/CommandMappers.cs`
  (`CapturePaymentMapper`), `Messaging/DependencyInjection.cs`
  (`ShipmentDispatched` on `payments-events`, `CapturePayment` on
  `payments-commands`)
- Modify: `Payments.Application/Admin/GetPayment/GetPaymentHandler.cs`,
  `PaymentView.cs`
- Modify: `src/Services/Ordering/Ordering.Application/Orders/FlagOrderForReview/`
  (new `PaymentCaptureFailedHandler.cs`),
  `Ordering.Infrastructure/Messaging/DependencyInjection.cs`,
  `CommandMappers.cs` (the known reasons)
- Modify: `src/BFF/Web.Bff/` and `Web.Bff.Persistence/`: the order
  projection consumes `PaymentCaptured` into two set-once columns
  (`CapturedAt`, `CapturedAmount`), as `PaymentAuthorised` is kept, with
  its migration, and `tools/bff-replay` replays it — the consumer §3.2's
  closure requires; the buyer's response is not changed
- Modify: `deploy/compose/rabbitmq/definitions.json` (Payments reads
  `Shipping.V1` and the two fault exchanges; Ordering and the BFF read
  theirs); run `deploy/compose/rabbitmq/check_permissions.py` and its
  suite
- Test: `tests/Payments.Api.Tests/` (`MessagingRegistrationTests`,
  `PaymentsEventEndpointTests`, `PaymentsCommandEndpointTests`, a
  `CapturePaymentMapperTests`, `PaymentEndpointsTests`, the schema
  suites), `tests/Ordering.Api.Tests/` (`MessagingRegistrationTests`,
  `OrderingCommandEndpointTests`), `tests/Ordering.Application.Tests/`
  for the handler, `tests/Web.Bff.Tests/` (projection, schema,
  registration, replay)

- [ ] Write the endpoint tests first: a `ShipmentDispatched` on the
  broker captures at the simulator and stages `PaymentCaptured`; an order
  whose amount ends `07` stages `PaymentCaptureFailed`; `CapturePayment`
  for a lower amount captures it; the admin read shows the captured
  amount and when; Ordering turns `PaymentCaptureFailed` into a
  `capture_failed` review row; the BFF's row holds the capture. Red.
- [ ] Implement, service by service; run each service's suites; green.
- [ ] Run `py -3.12 .github/messaging-gate/messaging_gate.py check` after
  Appendix E.1.1's rows move (Task 8 may be brought forward for that row
  alone).
- [ ] Commit per service: `feat(payments): …`, `feat(ordering): …`,
  `feat(bff): …`, `chore(deploy): …`.

### Task 7: the races

**Files:**
- Test: `tests/Payments.Api.Tests/CaptureRaceTests.cs`

Twenty rounds each on a real engine, in `ReconciliationRaceTests`' form:
- `CapturePaymentCommand` and `RecordOrderCancelledCommand` at once for
  an authorised payment: the round ends either `Captured` with one
  `Refund` row, one `PaymentCaptured` and one `PaymentRefunded`, or
  `Authorised` with one `Refund` row, one `PaymentRefunded` and one
  `PaymentCaptureFailed`;
- two `CapturePaymentCommand`s at once, one with no amount and one with
  the total: `Captured`, one `PaymentCaptured`;
- a signed `captured` notification and `CapturePaymentCommand` at once:
  `Captured`, one `PaymentCaptured`, the notification answered `204`.

- [ ] Write the three tests; run; expect green on the code as built.
- [ ] Remove `orders.LockAsync` from `CapturePaymentHandler`, see them
  fail, restore it; rebuild before any later `--no-build` run.
- [ ] Commit `test(payments): a capture against a cancellation, a second
  capture and its own notification`.

### Task 8: the decision and the chapters

**Files:**
- Create: `docs/backend-architecture/adr/ADR-257-…md` in
  `.claude/commands/new-adr.md`'s form, its path within the path-length
  gate's bound
- Modify: `appendix-a-adrs.md` (the row), `appendix-e-reference-domain.md`
  (E.1.1's rows for the three hosts, E.5's passages on what Payments
  consumes, accepts and publishes, the event lists), `09-messaging.md`
  (the review reasons), `docs/runbooks/order-review.md` (the new reason;
  `tools/game-day` pins runbook text), `deploy/compose/psp-simulator/README.md`
  if a scripted capture's meaning changes
- Footers `**Amended by [ADR-257](…)**` before the nav footer of each ADR
  whose sentence no longer holds: ADR-234 (capture called by nothing),
  ADR-241 (`captured` unapplied; capture and the status owed), ADR-245
  (a `captured` for an order not cancelled), ADR-246 (a capture for an
  `Unreturned` intent stays as it says — footer only if a sentence
  moves), ADR-252 and ADR-255 only where they name capture as owed

ADR-257 decides: the status and its two triggers; the call inside the
unit and the key; the failure recorded once and its event and review;
the provider's own report; the refund on cancellation and what of it is
owed to the refund lifecycle; that the loop claims nothing new; that
one-step channels are unchanged; the release rule for a status the
version before cannot read.

- [ ] Write the ADR, the row, the footers and the chapters; run the
  gates named in the brief; expect clean.
- [ ] Commit `docs(payments): ADR-257 and the chapters capture moves`.

### Task 9: the whole

- [ ] `dotnet build Platform.slnx` with no warning; `dotnet test
  --solution Platform.slnx --no-build`; a failure not this branch's is
  rerun alone and reported.
- [ ] `dotnet format whitespace --folder --verify-no-changes`, the
  comment, ADR-index, path-length, domain-name, messaging, SQL-style and
  secret gates, `deploy/observability/check.py`, the `tools/game-day`
  suite and the plan-size gate.
- [ ] Report: the design as built, every deviation from this plan, each
  result line, and what stays owed.
