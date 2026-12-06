# Payments acquiring, PR 7: the refund lifecycle

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans to implement this plan task-by-task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a refund has an identity, an amount and a status of its own, so
one captured payment can be refunded more than once, in part or in full,
by a bus command or an operator's endpoint; a refund the provider only
accepts is settled later by its notification or by the reconciliation
loop; and the three refunds Payments already makes go through that one
lifecycle.

**Architecture:** `Refund` stops being keyed by the order. It is keyed by
a `RefundId`, the id its provider is sent as the idempotency identity, and
carries the order, a kind (`Void` or `Refund`), a status (`Accepted`,
`Succeeded`, `Failed`), a reason and two instants. `payments.Refunds` is
reshaped in place: the old row becomes a `Void` row, or a `Refund` row
where its intent is `Captured`, already `Succeeded`. One command,
`RefundPaymentCommand`, serves the bus contract `RefundPayment` and
`POST /v1/payments/{orderId}/refunds`: under the order's lock it finds
the refund by id (a replay), holds the amount to what was captured less
every refund that has not failed, calls `IPaymentProvider.RefundAsync`
inside the unit and records the answer. `Refund.Succeed` raises
`PaymentRefunded`, once, with the refund's id and amount; `Refund.Fail`
raises `PaymentRefundFailed`, which Ordering consumes on
`ordering-commands` and turns into a review. A `refund_succeeded` or
`refund_failed` notification settles an `Accepted` refund in
`ApplyNotificationHandler`; where it never comes, the reconciliation
loop's claim, widened to intents with an accepted refund, reads
`ProviderPayment.Refunds` and settles it in `ApplyProviderStatusHandler`.
The intent gains no status: it stays `Captured` and its refunds are
summed.

**Tech stack:** .NET 10, EF Core and Dapper on SQL Server, MassTransit on
RabbitMQ, the neutral provider protocol v2 against the WireMock
simulator, xUnit v3 on Microsoft.Testing.Platform with Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`
(section 5's Refund bullet, 6.1, 6.3, 6.4, 7, 8, 9, 11 and 13). The
builder's rulings narrow it: the status a provider has only taken is
`Accepted`, as `RefundResult` and `ProviderRefund` name it, not
`Requested`; a failed refund is reported by an event Ordering consumes,
never by a send (ADR-241, ADR-257); the saga is not changed.

## Global constraints

- The blueprint is the specification: a chapter the code contradicts is
  amended in this pull request. The decision is ADR-258, and every ADR it
  makes untrue gets an "Amended by" footer naming the sentence.
  `docs/superpowers/` specs are not edited, and this plan is not edited
  after its commit; a deviation goes in ADR-258 and the report.
- Prose wraps at 80 columns, code at 120, British spelling; `.cs` files
  are CRLF; a comment says why, cites its owner and runs five lines at
  most; a warning fails the build and `#pragma` is not the way out.
- Exact pins only; no new package is expected.
- Test first: each task writes its failing test, sees it fail, then
  writes the code. Container tests are never skipped; a gate with a suite
  is tested and then run.
- A commit subject is `<type>(<scope>): <what changed, and where>`, the
  type one of `docs`, `feat`, `fix`, `chore`, `refactor`, `test`; no
  closing keyword for any issue anywhere.
- Every writer of a refund holds the order's lock
  (`IPaymentOrderStore.LockAsync`, or `RecordCancelledAsync`'s stamp), and
  every move of a `Refund` is guarded by its status and answers whether it
  was made, as `PaymentIntent`'s are (ADR-235).
- A refund is called inside the unit under that lock, as a capture is
  (ADR-257, ADR-070, ADR-218); `RefundRequest.IdempotencyKey` makes a
  retried unit a replay. The late return alone keeps calling with no unit
  open, as ADR-255 has it.
- A transient provider fault is never a decline: it throws, and the
  endpoint's retry and `ProviderChannelRedelivery` take it (ADR-247).
- The notification ingress still calls no provider (ADR-241).
- §3.2 closes in both directions, and the messaging gate holds it: every
  contract this change publishes has a consumer bound in the same change.
- The neutral protocol is not changed: no path, field or key moves, so
  `docs/protocols/README.md`'s versioning rule is not engaged.

## Review focus

1. Money returned twice: a replayed `RefundPayment`, a redelivered
   `OrderCancelled` after an operator's refund, a late return beside a
   refund made at the console, a retried unit after the provider answered
   (Tasks 4, 6, 10).
2. Money never returned: a refund the provider accepted whose
   notification is lost, or whose unit rolled back after the provider
   answered, is found by the loop; a failed one always reaches a person
   (Tasks 5, 6).
3. Two refunds of one payment at once never pass the refundable amount
   between them, and the sum of refunds that have not failed never
   exceeds what was captured (Tasks 4, 10).
4. A refund against its own notification, and a notification against a
   check: whichever commits first settles the refund, the other changes
   nothing (Tasks 5, 10).
5. One `PaymentRefunded` per refund, never two and never for an accepted
   or failed one; one `PaymentRefundFailed` per failed refund (Tasks 1, 5,
   10).
6. The data migration: a void row and a returned row of the old shape are
   both read after `Up`, each under the right kind and id, and `Down`
   runs (Task 3).
7. The loop's claim: an intent with an accepted refund is claimed once
   the refund is older than the pending age, by the index it had; a
   captured intent with none is never claimed; the pending-age histogram
   records pending payments alone (Task 5).
8. A gate that stops covering the newest surface: contract shapes, broker
   grants, the messaging gate, the gateway's routes, the write-endpoint
   rule and the OpenAPI document each see the new names (Tasks 2, 7, 9).

---

### Task 1: a refund has an identity and a lifecycle

**Files:**
- Create: `src/Services/Payments/Payments.Domain/Refunds/RefundId.cs`,
  `RefundKind.cs`, `RefundStatus.cs`
- Modify: `src/Services/Payments/Payments.Domain/Refunds/Refund.cs`,
  `IRefundRepository.cs`, `Events/PaymentRefundedDomainEvent.cs`
- Create: `Events/PaymentRefundFailedDomainEvent.cs`
- Modify: `src/Services/Payments/Payments.Domain/Intents/PaymentIntent.cs`
- Test: `tests/Payments.Domain.Tests/RefundTests.cs`,
  `RefundBoundaryTests.cs`, `PaymentIntentRefundTests.cs` (new)

- [ ] Tests first, without mocks: a void keeps the order's id as its
  own, is `Void` and `Succeeded` and raises `PaymentRefunded` with that
  id; `Refund.Requested` is `Accepted` and raises nothing; `Succeed` moves
  it once and raises one event with the refund's id and amount, a second
  call answers false and raises nothing; `Fail` likewise with
  `PaymentRefundFailed`; a failed refund does not succeed and a succeeded
  one does not fail; an amount of nothing or less throws.
  `Refund.Refundable` is what was captured less every `Refund`-kind row
  not `Failed`, and a void never counts. `PaymentIntent.AwaitRefund`
  owes a check for a `Captured` or `Unreturned` intent and for no other;
  `RecordOneStepReturn` moves `Unreturned` to `Declined` with
  `DeclineReasons.OneStepUnsupported`, raises nothing and ends the check.
- [ ] `Refund : AggregateRoot<RefundId>` with `Order`, `Kind`, `Status`,
  `Reference`, `Amount`, `Currency`, `Reason`, `RequestedAt`, `SettledAt`,
  `FailureReason`. Factories `Voided(PaymentIntent, now)` and
  `Requested(RefundId, OrderId, reference, amount, currency, reason,
  now)`; `Returned` goes. `IRefundRepository` becomes `GetAsync(RefundId)`,
  `ListAsync(OrderId)` and `Add`.
- [ ] Run `dotnet test --project tests/Payments.Domain.Tests`; commit.

### Task 2: the contracts

**Files:**
- Modify: `src/BuildingBlocks/Common.Contracts/Payments/V1/Commands.cs`
  (`RefundPayment`), `PaymentEvents.cs` (`PaymentRefundFailed`, and an
  optional `RefundId` on `PaymentRefunded`)
- Modify: `src/BuildingBlocks/Common.Contracts/Ordering/V1/Commands.cs`
  (`ReviewReasons.RefundFailed`, `refund_failed`)
- Modify: `Payments.Application/Integration/PaymentsIntegrationEventMapper.cs`
- Modify: `tests/Platform.IntegrationTests/Contracts/Payments/`
  (`PaymentsContracts.cs`, `contract-shapes.json` regenerated by the test
  that owns it), `docs/personal-data.md` where its gate asks
- Test: `tests/Payments.Application.Tests/`
  `PaymentsIntegrationEventMapperTests.cs`,
  `OutboxSerialisationTests.cs`

- [ ] Tests first: the mapper carries the refund's id on `PaymentRefunded`
  and maps `PaymentRefundFailedDomainEvent`; both serialise through the
  outbox's options.
- [ ] `RefundPayment(OrderId, RefundId, Amount, Currency, Reason)`, no
  subject (ADR-028). `PaymentRefundFailed` carries the order, the refund
  and an open reason code. `PaymentRefunded.RefundId` is nullable and
  not required, so a message of the version before still reads.
- [ ] Run both suites' contract classes; commit.

### Task 3: the table, reshaped in place

**Files:**
- Modify: `Payments.Infrastructure/Persistence/RefundConfiguration.cs`,
  `RefundRepository.cs`
- Create: a migration `ReshapeRefunds` under
  `Payments.Infrastructure/Persistence/Migrations/` (generated, then its
  `Up` and `Down` ordered and filled by hand; the snapshot regenerated)
- Test: `tests/Payments.Api.Tests/RefundMigrationTests.cs` (new),
  `DatabaseSmokeTests.cs` where it names the table's shape

- [ ] Test first, on a database of its own: migrate to
  `AddIntentCapture`, plant a void row (its intent `Authorised`) and a
  returned row (its intent `Captured`) in the old shape, migrate up, and
  read both through `IRefundRepository`: the void is `Void`, `Succeeded`,
  keyed by its order's id; the other is `Refund`, `Succeeded`, keyed by
  `RefundRequest.CancellationRefundId` of its order, which the SQL must
  compute as the C# does; each keeps its reference, money and instant.
  Then migrate down to `AddIntentCapture` with a second and a failed
  refund planted, and the old shape reads one row an order.
- [ ] `Up`: add `RefundId`, `Kind`, `Status`, `Reason`, `SettledAt`,
  `FailureReason` nullable; fill them from the join to `PaymentIntents`;
  make the first four `NOT NULL`; move the primary key from `OrderId` to
  `RefundId`; index `OrderId`. The column `VoidedAt` keeps its name and
  holds `RequestedAt`: the version before reads it, and its rename is a
  contract step for the release after (§7.4). `Down` deletes what the old
  key cannot hold, drops the columns and restores the key.
- [ ] No row version on `Refund`: every writer holds the order's lock.
- [ ] Run the migration test and `DatabaseSmokeTests`; commit.

### Task 4: `RefundPaymentCommand`

**Files:**
- Create: `Payments.Application/Refunds/RefundPayment/RefundPaymentCommand.cs`,
  `RefundPaymentHandler.cs`, `RefundErrors.cs`,
  `RefundPaymentValidator.cs`, and
  `Payments.Application/Refunds/RefundAnswers.cs`
- Test: `tests/Payments.Application.Tests/RefundPaymentHandlerTests.cs`
  (new), `PaymentFakes.cs` (a recording refund repository, a
  `PartialRefund` switch on `RecordingProvider`)

- [ ] Tests first, with the fakes: a full refund of a captured intent
  calls once under the caller's id and records `Succeeded`, `Accepted`
  (and owes a check) or `Failed` by the provider's answer; a second
  command under the same id with the same money makes no call and
  succeeds; the same id with other money, another order's id or a void's
  is refused; nothing captured, an amount above the refundable one, a
  currency other than the intent's and a part on a channel whose
  `ProviderCapabilities.PartialRefund` is unset are each refused with
  their code and no call; two parts that fit are both made and a third
  that does not is refused; a failed refund frees its amount; the lock is
  taken before the intent is read; a fault leaves no row.
- [ ] `RefundErrors`: `payment.refund.nothing_captured`,
  `payment.refund.above_refundable`, `payment.refund.currency_mismatch`,
  `payment.refund.partial_unsupported`, `payment.refund.id_in_use`, all
  `Error.Rule`.
- [ ] `RefundAnswers.Record` is the one place a `RefundResult` becomes a
  row's status, for this handler and Task 6's three callers.
- [ ] The validator holds the command to what the wire may carry: ids not
  empty, an amount above nothing that the currency's minor units can
  state, a three-letter currency, a reason `ThirdPartyText.Recordable`
  within `ProviderLimits.MaxReasonLength`.
- [ ] Run `--filter-class "*RefundPaymentHandlerTests"`; commit.

### Task 5: settlement, by notification and by the loop

**Files:**
- Create: `Payments.Application/Refunds/RefundVerdict.cs`
- Modify: `Payments.Application/Intents/ProviderVerdict.cs` (its first
  arm's remark), `Notifications/ApplyNotification/ApplyNotificationHandler.cs`,
  `Reconciliation/ApplyProviderStatus/ApplyProviderStatusHandler.cs`,
  `Reconciliation/ReconciliationOutcomes.cs` (remarks only: no new name)
- Modify: `Payments.Infrastructure/Reconciliation/ReconciliationClaims.cs`
  (`ClaimSql`), `ReconciliationWorker.cs` (the pending-age record)
- Test: `tests/Payments.Application.Tests/RefundVerdictTests.cs` (new),
  `ApplyNotificationHandlerTests.cs`, `ApplyProviderStatusHandlerTests.cs`,
  `ProviderVerdictTests.cs`;
  `tests/Payments.Worker.Tests/ReconciliationTests.cs`;
  `tests/Payments.Api.Tests/NotificationEndpointTests.cs`

- [ ] Tests first. `RefundVerdict`: `refund_succeeded` for an `Accepted`
  refund of this order is `applied` and raises `PaymentRefunded`; for a
  `Succeeded` one a `repeat`; for a `Failed` one a `conflict`; with
  another amount or currency a `mismatch`; for no refund this service
  holds, or another order's, `unapplied`. `refund_failed` mirrors it. A
  one-step refund that succeeds moves its `Unreturned` intent
  (`RecordOneStepReturn`); the last accepted refund settled ends the
  intent's check.
- [ ] The loop: `ApplyProviderStatusHandler`, finding a `Captured` or
  `Unreturned` intent with a check owed, settles each `Accepted` refund
  the answer shows `succeeded` or `failed`, counts `settled` where one
  moved and `pending` where none did, and ends the check when none is
  left. Worker tests on a real engine: an accepted refund older than
  `ReconciliationOptions.PendingAge` is claimed and settled; a younger
  one is left to its notification; a captured intent with no accepted
  refund is never claimed; the pending-age histogram is not fed by a
  captured intent.
- [ ] `ClaimSql` gains the second arm, `Status IN ('Captured',
  'Unreturned')` with an accepted refund requested by `@OpenedBy`, and
  keeps `IX_PaymentIntents_NextCheckAt` as its seek.
- [ ] Check `deploy/observability/alerts/platform-alerts.yaml`'s
  `platform-payments` group and `docs/runbooks/payment-*.md` for
  statements about `settled` and `pending` that a refund now also makes
  true or false, and amend them (Task 12 lists the files).
- [ ] Run the three suites' classes; commit.

### Task 6: the three refunds that exist go through it

**Files:**
- Modify: `Payments.Application/Orders/RecordOrderCancelled/`
  `RecordOrderCancelledHandler.cs`,
  `Intents/ApplyStartResult/ApplyStartResultHandler.cs`,
  `Reconciliation/ReconcilePayment/ReconcilePaymentHandler.cs`,
  `Reconciliation/RecordLateReturn/RecordLateReturnCommand.cs`,
  `RecordLateReturnHandler.cs`
- Test: `RecordOrderCancelledHandlerTests.cs`,
  `ApplyStartResultHandlerTests.cs`, `ReconcilePaymentHandlerTests.cs`,
  `RecordLateReturnHandlerTests.cs`;
  `tests/Payments.Api.Tests/VoidOnCancellationTests.cs`,
  `CaptureEndpointTests.cs`, `CaptureRaceTests.cs` where they pin the old
  outcome of an accepted or declined cancellation refund

- [ ] Cancellation of a `Captured` intent: tests first. It refunds what
  is still refundable under `RefundRequest.CancellationRefundId`, nothing
  where that row exists or nothing is left; `Accepted` is a row that a
  notification or a check settles, `Declined` a `Failed` row and
  `PaymentRefundFailed`. The void keeps its behaviour and its event.
- [ ] One step (ADR-234, ADR-246): tests first. The refund made at once
  writes a row under `RefundRequest.OneStepRefundId`; `Succeeded`
  declines the intent as before; `Accepted` or `Declined` keeps the
  intent `Unreturned` and its fault as before, with an `Accepted` row
  that settles later or a `Failed` one. The answer that finds the intent
  `Cancelled` keeps its roll-back on a refund not made at once.
- [ ] The late return (ADR-255): tests first. `RecordLateReturnCommand`
  carries what the provider holds of the refund under
  `RefundRequest.LateRefundId`; the handler writes or settles that row
  and keeps the outcomes `returning`, `returned` and `unreturned` exactly
  as they are counted today. A late authorisation's void writes no row.
- [ ] Run the four application classes and the three API classes; commit.

### Task 7: the bus, the endpoint, the read

**Files:**
- Modify: `Payments.Infrastructure/Messaging/CommandMappers.cs`
  (`RefundPaymentMapper`), `Messaging/DependencyInjection.cs`, the
  service's message type map in `Payments.Infrastructure/DependencyInjection.cs`
- Modify: `Payments.Api/Endpoints/PaymentEndpoints.cs`
  (`RefundPayment`, `POST /v1/payments/{orderId:guid}/refunds`,
  `payments:admin`, `RetrySafe(RetrySafety.Convergent)`)
- Modify: `Payments.Application/Admin/GetPayment/GetPaymentHandler.cs`,
  `PaymentView.cs` (`Refunds`, a list; `Refund` goes)
- Modify: `src/Gateway/Gateway.Api/appsettings.json` (a route
  `payments-refund`, `POST`, the order's id constrained to a GUID so the
  ingress stays off the edge), the Helm and Compose copies of the route
  list if any, `deploy/compose/keycloak/realm-export.json` (the
  permission's description only)
- Test: `tests/Payments.Api.Tests/RefundPaymentMapperTests.cs` (new),
  `RefundEndpointTests.cs` (new: the bus command and the HTTP route over
  a real broker, engine and simulator), `PaymentEndpointsTests.cs`,
  `WriteEndpointRuleTests.cs`, `EndpointSecurityTests.cs`,
  `AuthorizationPolicyTests.cs`, `MessagingRegistrationTests.cs`,
  `PaymentsCommandEndpointTests.cs`, the OpenAPI snapshot's test;
  `tests/Gateway.Api.Tests/ProxiedRouteTests.cs`

- [ ] Tests first: the mapper refuses what the validator refuses, as a
  `ContractMappingException`; the route answers 200 with the payment as
  it now reads, 422 with the stable code for each refusal, 400 for a body
  the validator refuses, 401 and 403 without the permission, and the same
  body twice makes one provider call; the read lists a void and two
  refunds with id, kind, amount, status, reason and instants; the gateway
  forwards the `POST` under `payments:admin` and still forwards no `POST`
  to `notifications/{channel}`.
- [ ] If the realm export's edit is refused, stop that edit and report
  the sentence owed.
- [ ] Run the named classes; commit.

### Task 8: the other hosts

**Files:**
- Create: `src/Services/Ordering/Ordering.Application/Orders/`
  `FlagOrderForReview/PaymentRefundFailedHandler.cs`
- Modify: `Ordering.Infrastructure/Messaging/DependencyInjection.cs`,
  `CommandMappers.cs` (the reason list)
- Create: a BFF migration `AddOrderRefunds` and its row type under
  `src/BFF/Web.Bff.Persistence/`
- Modify: `src/BFF/Web.Bff/Orders/OrderProjection.cs` (`RefundedSql`)
- Test: `tests/Ordering.Application.Tests/PaymentRefundFailedHandlerTests.cs`
  (new), `tests/Ordering.Api.Tests/MessagingRegistrationTests.cs`,
  `OrderingCommandEndpointTests.cs`; `tests/Web.Bff.Tests` (the
  projection's refund tests, `ReplayTests.cs`, a migration test that
  plants an order refunded in the old shape and runs `Up` and `Down`);
  `tests/Notifications.Worker.Tests/NotificationsEventsTests.cs`

- [ ] Ordering, test first: `PaymentRefundFailed` raises a review under
  `ReviewReasons.RefundFailed`, beside the saga, as
  `PaymentCaptureFailedHandler` does.
- [ ] The BFF, tests first: two `PaymentRefunded` of one order under two
  refund ids sum into `RefundedAmount` and keep the earlier instant; the
  same one delivered or replayed twice counts once; one with no refund id
  (the version before) is keyed by the order's id. `bff.OrderRefunds`
  holds one row a refund and goes with its order's row.
- [ ] Notifications, test only unless it fails: two refunds of one order
  are two notices, each with its own amount, and one refund delivered
  twice is one. `tools/bff-replay/ReplayedEvents.cs` already lists
  `PaymentRefunded`; `PaymentRefundFailed` is no projection's event.
- [ ] Run each suite's named classes; commit per host.

### Task 9: the broker and the gates that list names

**Files:**
- Modify: `deploy/compose/rabbitmq/definitions.json` and its permission
  gate's expectations, `.github/messaging-gate/` data where it lists
  contracts, each service's `MessagingRegistrationTests`,
  `tests/Platform.IntegrationTests/` (the journey gains a partial refund
  and the refund of the rest; the whole project is run)

- [ ] Run each gate's own suite, then the gate.
- [ ] Commit.

### Task 10: the races

**Files:**
- Create: `tests/Payments.Api.Tests/RefundRaceTests.cs`, in
  `CaptureRaceTests`' style, twenty rounds each on real locks

- [ ] Two refunds at once whose sum passes what was captured: one is
  made, one refused, one call. Two commands under one refund id at once:
  one call's worth of money, one row, one `PaymentRefunded`.
- [ ] A refund the provider accepts against its own `refund_succeeded`:
  the refund ends `Succeeded` whichever order they commit in or is left
  `Accepted` with the event `unapplied`, and one `PaymentRefunded` at
  most is staged, never two.
- [ ] A `refund_succeeded` against a check that reads the refund
  succeeded: one `PaymentRefunded`.
- [ ] A refund against a cancellation of the same captured order: the
  refunds that have not failed sum to what was captured, never more.
- [ ] Each must fail with the lock removed from the handler it guards;
  say in the test's remark which line that is. Commit.

### Task 11: the simulator and its console

**Files:**
- Modify: `tools/psp-simulator/SimulatorCommand.cs`, `ProviderSide.cs`
- Modify: `deploy/compose/psp-simulator/README.md`, mappings only if a
  scenario is missing
- Test: `tests/Payments.Api.Tests/ProviderSideTests.cs`,
  `ProviderSideIngressTests.cs`, `ProtocolDocumentTests.cs`

- [ ] Tests first: the console finds the newest refund the simulator
  answered `accepted` in its log, or the one a `--refund` names, reports
  `refund_succeeded` or `refund_failed` for it signed, with the refund's
  id and amount, and pins the payment's read to show the refund settled,
  so a check agrees with the notification.
- [ ] The README's tables say what an accepted refund now needs to
  settle, and its "does not do on its own" paragraph stays true.
- [ ] Commit.

### Task 12: the decision, the chapters, the runbooks

**Files:**
- Create: `docs/backend-architecture/adr/ADR-258-….md`, titled with every
  ADR it amends and its slug cut to fit `path_length_gate.py`'s limit
- Modify: `docs/backend-architecture/appendix-a-adrs.md` (one row), and a
  footer on each of ADR-234, ADR-241, ADR-246, ADR-248, ADR-252, ADR-255
  and ADR-257, and on ADR-249, ADR-256 and ADR-051 where a sentence of
  theirs no longer holds
- Modify: `docs/backend-architecture/appendix-e-reference-domain.md`
  (Payments' row, what it accepts, consumes and publishes, the endpoint
  and route tables, the contract list), `09-messaging.md` (the review
  reasons), `03-bounded-contexts.md`, `10-api-gateway.md` and
  `11-identity-authorization.md` where they list the route or the
  permission's reach, `13-observability.md` where the loop's outcomes are
  described
- Modify: `docs/runbooks/order-review.md` (a `refund_failed` section;
  each "refund at the provider by hand" pointed at the endpoint where it
  applies), `docs/runbooks/payment-*.md`, `docs/protocols/README.md` only
  if a statement about the protocol's use changes, `deploy/helm/README.md`
  where it says the gateway forwards `GET` alone

- [ ] Read `.github/domain-name-gate/README.md` before a chapter line.
- [ ] ADR-258 says what was decided, why the intent has no `Refunded`
  status, why the table was reshaped and not joined by a second, why
  Payments does not roll across this release, and what stays owed.
- [ ] Run the ADR index gate with `--base origin/main`, the path-length
  gate, the domain-name gate, `tools/game-day`'s tests and
  `deploy/observability`'s; commit the record apart from the runbooks.

### Task 13: the whole

- [ ] `git fetch origin`, rebase if `origin/main` moved.
- [ ] `dotnet build Platform.slnx` with no warning; each reachable test
  project by `dotnet test --project`, one at a time, never the solution
  (issue 2419): the Payments five, Ordering's application and API suites,
  the BFF's, Notifications', the gateway's, `Platform.IntegrationTests`
  whole, and any suite a shared contract reaches.
- [ ] `dotnet format whitespace --folder --verify-no-changes`; the
  comment gate with `--base origin/main`; the ADR index, path-length,
  domain-name, messaging, SQL style, secret-scan and plan-size gates;
  `deploy/observability/check.py`; the two `unittest` discoveries; the
  broker permission gate; every gate whose README names the gateway's
  routes, the OpenAPI document or the realm.
- [ ] Report: the design as built, each deviation from this plan and why,
  each result line, each flake, what is owed.
