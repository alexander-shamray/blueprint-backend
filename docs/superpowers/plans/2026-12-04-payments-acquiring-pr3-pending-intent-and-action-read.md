# Payments PR 3: a pending intent and the action read — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans to implement this plan task-by-task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A payment may wait on its customer: Payments commits a `Pending`
intent, calls Start outside the order's lock, stores the action the
provider hands back, and serves it to the order's owner.

**Architecture:** `AuthorisePaymentCommand` stops being one unit of work.
Its handler dispatches a short unit that opens the intent, calls the
channel's `StartAsync` with no transaction open, and dispatches a second
short unit that applies the answer under the order's lock, guarded by the
intent's status. `OrderCancelled` moves a `Pending` intent to `Cancelled`
and publishes the verdict the saga waits on. A new authenticated route
reads the action for the principal's own order.

**Tech stack:** .NET 10, EF Core migrations, Dapper for the read,
MassTransit, YARP route configuration, WireMock simulator mappings
(`start-redirect.json`, `start-display.json` already exist).

**Spec:**
[`../specs/2026-12-04-payments-acquiring-design.md`](../specs/2026-12-04-payments-acquiring-design.md),
sections 5 (*Open*, *Customer action*, *Cancellation*), 7 (the action
read), 8 (the intent's fields) and 12 (the first ADR). Third pull request
of the series; the first two are #2314 and #2321.

## Global constraints

- `docs/change-locality.md`, `docs/style-guide.md`: prose at 80 columns,
  code at 120, British spelling, comments say why and cite their owner.
  `.cs` files are CRLF with no BOM; warnings are errors.
- ADRs are superseded, never rewritten. The new one is the next free
  number at the time of the commit (ADR-235 on `main` at 4ba49794d);
  check `docs/backend-architecture/appendix-a-adrs.md` on `origin/main`
  again before the pull request is opened and before it is merged.
- No type, option, route or document names a country, bank or provider.
- The action's value (a URL or a code) is a bearer value: it is never on
  the broker, in a log line, a trace attribute, a metric label, an
  exception message or the admin read.
- `AuthorisePayment` carries no subject (ADR-028). Changes to
  `Common.Contracts.Payments.V1` are additive.
- A cancellation Payments has recorded declines the next authorisation
  (ADR-049); that rule stays. Void and refund stay inside the transaction
  and the order's lock (ADR-218); only Start moves out.
- The saga is not changed.
- Out of scope, each a later pull request of the series: the notification
  ingress, the reconciliation worker, capture, refund commands,
  `FlagOrderForReview` from Payments.

## Decisions this plan makes

1. **The two units are two commands behind one.** `OpenPaymentCommand`
   and `ApplyStartResultCommand` run through the full pipeline, so their
   domain events are staged (the `TrackingWorker.PollAsync` pattern, not
   `FulfilmentWorker.CommitAsync`'s). `AuthorisePaymentCommand` keeps its
   name and its `CommandConsumer` binding, so the messaging gate and
   ADR-070's declared consumer call are untouched.
2. **A command may decline its own unit of work.** `TransactionBehavior`
   opens a transaction for every command and a nested dispatch joins it,
   so the handler above cannot sit inside one. A marker interface in
   `Common.Application`, `ISpansUnitsOfWork`, makes `TransactionBehavior`
   call `next()` without a unit; the handler may then touch no repository
   itself, which an architecture test holds. §6.3 states the exception.
3. **A redelivery finishes what a crash left.** With no worker yet, the
   broker's redelivery is the recovery: the inbox row is written after the
   consumer, so a process that dies between the first commit and the
   second is asked again. `OpenPaymentCommand` answers *start* for a new
   intent, for a `Pending` one with no reference, and for a `Cancelled`
   one with no reference; Start is repeated under `start:{OrderId}` and
   the provider answers as it did. It answers *nothing to do* for every
   other intent.
4. **`PaymentActionRequired` is not published yet.** The messaging gate
   refuses an event no row consumes, and nothing consumes this one until
   a client-facing consumer exists. The client reads the action after
   checkout; an issue records the event and its consumer. This is a
   deviation from spec section 9 and is the owner's to overrule.
5. **An answer that arrives after a cancellation is undone, not
   reported.** The second unit finds the intent `Cancelled`: it voids an
   `Authorised` or `ActionRequired` answer, refunds a `Captured` one,
   records the reference so a redelivery stops, and publishes nothing —
   the cancellation already published the verdict. Spec section 5's
   `FlagOrderForReview` for a late payment comes with the notification
   ingress, where a payment can arrive long after the void.
6. **One-step capture keeps PR 2's rule** (refund and decline as
   `one_step_unsupported`) until the capture pull request.
7. **An expired action is not found.** The read answers 404 once
   `ActionExpiresAt` has passed, although the intent is still `Pending`.

## Review focus

1. A cancellation between the two units: the intent ends `Cancelled`, the
   provider's payment is voided, exactly one `PaymentDeclined` is
   published and no `PaymentAuthorised`.
2. A redelivery after the first unit committed and the process died:
   Start is asked again under the same key and one verdict is recorded.
3. Another customer's token on the action read answers 404, never 403 and
   never the value; an erased payer's order answers 404.
4. No log line, exception message or admin read holds the action's value,
   including through a record's generated `ToString`.
5. Two deliveries applying the same answer: the second changes nothing
   and publishes nothing.

Each has its test in the task that owns the code.

## File structure

| Path | Change |
|---|---|
| `src/BuildingBlocks/Common.Application/ISpansUnitsOfWork.cs` | New marker |
| `src/BuildingBlocks/Common.Application/TransactionBehavior.cs` | Skips a marked command |
| `src/Services/Payments/Payments.Domain/Intents/PaymentIntent.cs`, `PaymentIntentStatus.cs`, `PaymentAction.cs` (new), `DeclineReasons.cs` | Statuses, action, transitions |
| `src/Services/Payments/Payments.Application/Intents/AuthorisePayment/` | `AuthorisePaymentHandler` becomes the orchestrator; `OpenPayment/` and `ApplyStartResult/` beside it |
| `src/Services/Payments/Payments.Application/Orders/RecordOrderCancelled/RecordOrderCancelledHandler.cs` | Cancels a `Pending` intent |
| `src/Services/Payments/Payments.Application/Intents/GetPaymentAction/` | New query, handler, view |
| `src/Services/Payments/Payments.Application/Provider/ProviderAction.cs`, `StartResult.cs` | `ToString` without the payload |
| `src/Services/Payments/Payments.Infrastructure/Persistence/` | Configuration, migration `AddIntentAction` |
| `src/Services/Payments/Payments.Api/Endpoints/PaymentEndpoints.cs` | The customer's group and route |
| `src/Gateway/Gateway.Api/appsettings.json` | Route `payments-action` |
| `tests/…` | As each task names |
| `docs/backend-architecture/` | ADR, Appendix A row, §3.2, §6.3, §9.6, §10.2, Appendix E.5, E.6.1 |

---

### Task 1: a command may span units of work

**Files:**
- Create: `src/BuildingBlocks/Common.Application/ISpansUnitsOfWork.cs`
- Modify: `src/BuildingBlocks/Common.Application/TransactionBehavior.cs`
- Test: the existing test class for `TransactionBehavior` in
  `tests/Common.Application.Tests` (find it by symbol)

**Interfaces:**
- Produces: `public interface ISpansUnitsOfWork;` — a command that
  implements it is handed to `next()` with no unit opened, no marker
  written and no domain events dispatched.

- [ ] **Step 1: failing tests.**
  `A_command_that_spans_units_of_work_is_handled_with_no_transaction_open`
  (the fake unit of work records zero `ExecuteAsync` calls and the
  handler's result is returned) and
  `A_command_that_spans_units_of_work_and_carries_a_key_is_refused` (an
  `IdempotencyContext.Key` on a marked command throws
  `InvariantViolationException`: its inner commands are what a key
  belongs to).
- [ ] **Step 2: run them; expected FAIL** (`ExecuteAsync` called once).
- [ ] **Step 3: implement** the marker and the two branches at the top of
  `TransactionBehavior.HandleAsync`.
- [ ] **Step 4: run `tests/Common.Application.Tests`; expected PASS.**
- [ ] **Step 5: commit** `feat(application): a command may span units of
  work`.

### Task 2: the intent's states

**Files:**
- Modify: `Payments.Domain/Intents/PaymentIntent.cs`,
  `PaymentIntentStatus.cs`, `DeclineReasons.cs`
- Create: `Payments.Domain/Intents/PaymentAction.cs`
- Test: `tests/Payments.Domain.Tests/PaymentIntentTests.cs`,
  `RefundBoundaryTests.cs`

**Interfaces — produces:**
- `PaymentIntentStatus`: `Pending`, `Authorised`, `Declined`, `Cancelled`.
- `sealed record PaymentAction(string Kind, string Value,
  DateTimeOffset ExpiresAt)` with `PaymentAction.Redirect = "redirect"`,
  `PaymentAction.Display = "display"`, `MaxValueLength = 2048`; its
  constructor refuses another kind, an empty or over-long value;
  `ToString()` prints kind and expiry only.
- `PaymentIntent.Open(OrderId id, decimal amount, string currency,
  string channel, DateTimeOffset now)` → `Pending`, no event.
- `bool RequireAction(string reference, PaymentAction action)` — from
  `Pending` with no reference; sets `Reference`, `Action`.
- `bool Authorise(string reference, DateTimeOffset now)` — from
  `Pending`; clears `Action`; raises `PaymentAuthorisedDomainEvent`.
- `bool Decline(string reason, DateTimeOffset now)` — from `Pending`;
  clears `Action`; raises `PaymentDeclinedDomainEvent`.
- `bool Cancel(DateTimeOffset now)` — from `Pending`; clears `Action`;
  sets `DeclineReason = DeclineReasons.OrderCancelled`; raises
  `PaymentDeclinedDomainEvent`.
- `bool RecordSettledReference(string reference)` — from `Cancelled`
  with no reference; decision 5's stop for a redelivery.
- Each returns `false` and changes nothing from any other status. The
  static `Authorise(…)` and `Decline(…)` factories are renamed
  `Authorised(…)` and `Declined(…)`; `Declined` stays the path for
  ADR-049's decline without a provider call.

- [ ] **Step 1: failing tests**, one fact per rule above, named for the
  behaviour: `An_opened_intent_is_pending_and_raises_nothing`,
  `A_pending_intent_that_needs_its_customer_keeps_the_action`,
  `Authorising_clears_the_action_and_raises_the_verdict`,
  `Cancelling_a_pending_intent_raises_a_decline_for_the_cancellation`,
  `A_second_report_of_an_outcome_changes_nothing_and_raises_nothing`
  (theory over the four transitions from each terminal status),
  `An_action_of_an_unknown_kind_is_refused`,
  `An_action_prints_without_its_value`,
  `A_cancelled_intent_records_the_reference_it_settled_once`.
- [ ] **Step 2: run; expected FAIL** (members missing).
- [ ] **Step 3: implement.** `Refund.Voided` keeps requiring
  `Authorised`.
- [ ] **Step 4: run `tests/Payments.Domain.Tests`; expected PASS.**
- [ ] **Step 5: commit** `feat(payments): an intent may be pending on its
  customer`.

### Task 3: persistence

**Files:**
- Modify: `Payments.Infrastructure/Persistence/PaymentIntentConfiguration.cs`,
  `PaymentIntentRepository` (add nothing if `GetAsync` returns a tracked
  entity; say so in the commit)
- Create: migration `AddIntentAction` (command in `CLAUDE.md`, with
  Payments' projects)
- Test: `tests/Payments.Api.Tests/DatabaseSmokeTests.cs`

**Interfaces — produces:** columns `ActionKind nvarchar(16) null`,
`ActionValue nvarchar(2048) null`, `ActionExpiresAt datetimeoffset null`
on `payments.PaymentIntents`, mapped as an owned `PaymentAction` that is
null when all three are.

- [ ] **Step 1: failing test**
  `A_pending_intent_round_trips_with_its_action_and_loses_it_when_authorised`
  over the migrated schema.
- [ ] **Step 2: run; expected FAIL** (invalid column).
- [ ] **Step 3: map and add the migration**; no BOM on the new file;
  `dotnet format --verify-no-changes`.
- [ ] **Step 4: run the test and `RetentionMapTests`,
  `MigratorCommandTimeoutTests`; expected PASS.**
- [ ] **Step 5: commit** `feat(payments): the intent's action columns`.

### Task 4: open, start outside the lock, apply

**Files:**
- Create: `Payments.Application/Intents/OpenPayment/OpenPaymentCommand.cs`,
  `OpenPaymentHandler.cs`, `PaymentStart.cs`;
  `Payments.Application/Intents/ApplyStartResult/ApplyStartResultCommand.cs`,
  `ApplyStartResultHandler.cs`
- Modify: `AuthorisePaymentCommand.cs` (implements `ISpansUnitsOfWork`),
  `AuthorisePaymentHandler.cs`,
  `Payments.Application/Provider/ProviderAction.cs`, `StartResult.cs`,
  `Payments.Domain/Intents/DeclineReasons.cs` (remove
  `ActionUnsupported`)
- Test: `tests/Payments.Application.Tests/OpenPaymentHandlerTests.cs`,
  `ApplyStartResultHandlerTests.cs`, `AuthorisePaymentHandlerTests.cs`
  (rewritten around the two dispatches), `StartResultTests.cs`,
  `ArchitectureTests.cs`, `IdempotencyOptInTests.cs`

**Interfaces:**
- `OpenPaymentCommand(OrderId Order, decimal Amount, string Currency)
  : ICommand<Result<PaymentStart?>>`.
  `PaymentStart(string Channel, StartRequest Request)`; `null` means
  nothing to start.
- `ApplyStartResultCommand(OrderId Order, string Channel,
  StartResult Result) : ICommand<Result>`.
- `OpenPaymentHandler`, in order: `orders.LockAsync`; an existing intent
  with different money throws `PaymentMismatchException`; an existing
  intent answers by decision 3; a placed record with different money
  throws; a cancelled record adds `PaymentIntent.Declined(…,
  OrderCancelled)` and answers `null`; no placed record throws
  `PaymentOrderNotYetKnownException`; otherwise adds
  `PaymentIntent.Open(…, channels.Default, now)` and answers the start.
  It calls no provider.
- `AuthorisePaymentHandler`: dispatch open; on `null` return; call
  `channels.For(start.Channel).StartAsync(start.Request, ct)`; dispatch
  apply. It takes `IDispatcher`, `IPaymentChannels` and nothing else.
- `ApplyStartResultHandler`, in order: `orders.LockAsync`; load the
  intent (absent throws `InvariantViolationException`); then by status:
  - `Pending`: `Authorised` → `Authorise`; `Declined` → `Decline`;
    `ActionRequired` → `RequireAction` (a provider action maps to
    `PaymentAction`; a kind outside the two throws
    `PaymentMismatchException`); `Captured` → PR 2's refund, then
    `Decline(OneStepUnsupported)`, a refund that is not `Succeeded`
    throwing `PaymentMismatchException`.
  - `Cancelled` with no reference: `Authorised` or `ActionRequired` →
    `VoidAsync`; `Captured` → the same refund; `Declined` → nothing;
    then `RecordSettledReference` when the answer has a reference.
  - Anything else: return success, change nothing.
- `ProviderAction` and `StartResult.ActionRequired` override
  `PrintMembers` so the payload is not printed.

- [ ] **Step 1: failing tests.** `OpenPaymentHandlerTests`: the PR 2
  facts about the lock, the mismatch, the cancelled record and the
  unknown order move here unchanged in meaning, plus
  `A_new_order_gets_a_pending_intent_and_a_start_to_make`,
  `A_pending_intent_with_no_reference_is_started_again`,
  `A_cancelled_intent_with_no_reference_is_started_again_so_it_can_be_undone`,
  `An_intent_that_has_its_answer_starts_nothing` (theory: authorised,
  declined, pending with a reference, cancelled with a reference),
  `Opening_calls_no_provider`.
  `ApplyStartResultHandlerTests`: one fact per row of the table above,
  plus `The_record_is_locked_before_the_intent_is_read`,
  `An_answer_applied_twice_changes_nothing_the_second_time`,
  `An_answer_for_a_cancelled_order_is_voided_and_no_verdict_is_raised`,
  `A_captured_answer_for_a_cancelled_order_is_refunded`.
  `AuthorisePaymentHandlerTests`: `The_provider_is_asked_between_the_two_units`
  (a recording dispatcher and provider assert the order open, start,
  apply), `Nothing_to_start_asks_no_provider`,
  `A_start_that_fails_leaves_the_intent_pending` (the provider throws
  `PaymentProviderUnavailableException`; no apply is dispatched and the
  exception leaves the handler).
  `StartResultTests`: `An_action_required_answer_prints_without_its_payload`.
  `ArchitectureTests`:
  `A_command_that_spans_units_of_work_has_a_handler_that_holds_no_repository`
  (reflection over the handler's constructor parameters: none is an
  `I…Repository` or `IPaymentOrderStore`).
- [ ] **Step 2: run; expected FAIL** (types missing).
- [ ] **Step 3: implement.** The `Authorised` log line moves to
  `ApplyStartResultHandler`; no log line takes a `StartResult` or a
  `ProviderAction` as an argument.
- [ ] **Step 4: run `tests/Payments.Application.Tests`; expected PASS.**
- [ ] **Step 5: commit** `feat(payments): Start is called between two
  units of work`.

### Task 5: a cancellation while pending

**Files:**
- Modify: `RecordOrderCancelledHandler.cs`
- Test: `tests/Payments.Application.Tests/RecordOrderCancelledHandlerTests.cs`

**Interfaces:** after `RecordCancelledAsync`, a `Pending` intent: when it
has a reference, `channels.For(intent.Channel).VoidAsync` first; then
`intent.Cancel(now)`. An `Authorised` intent keeps today's void and
`Refund.Voided`. Other statuses change nothing.

- [ ] **Step 1: failing tests**
  `A_pending_intent_with_an_action_is_cancelled_at_the_provider_and_declined`,
  `A_pending_intent_not_yet_started_is_cancelled_and_declined_with_no_provider_call`,
  `A_cancellation_delivered_twice_declines_once`,
  `A_void_that_fails_leaves_the_intent_pending` (the exception leaves
  the handler, the intent is unchanged).
- [ ] **Step 2: run; expected FAIL.**
- [ ] **Step 3: implement.**
- [ ] **Step 4: run the class; expected PASS.**
- [ ] **Step 5: commit** `feat(payments): a cancellation ends a pending
  payment`.

### Task 6: over the real broker and database

**Files:**
- Modify: `tests/Payments.TestSupport/PausingPaymentProvider.cs` (the
  gate now holds between the two units; its comment says so),
  `tests/Payments.TestSupport/PaymentsApiFactory.cs`
- Create: `tests/Payments.TestSupport/CapturedLogs.cs` (shape of
  `tests/Shipping.TestSupport/CapturedLogs.cs`)
- Test: `tests/Payments.Api.Tests/PaymentsCommandEndpointTests.cs`,
  `VoidOnCancellationTests.cs`, `EndpointConcurrencyTests.cs`,
  `ConsumerCallRuleTests.cs`, `RedeliveryCaseRuleTests.cs`

- [ ] **Step 1: failing tests.**
  In `PaymentsCommandEndpointTests`:
  `An_amount_that_needs_the_customer_leaves_a_pending_intent_and_publishes_no_verdict`
  (minor units ending 03),
  `A_display_action_is_stored_as_the_provider_gave_it` (ending 04),
  `A_start_that_fails_is_redelivered_and_finishes_the_pending_intent`
  (ending 05 once, then the mapping swapped),
  `A_commit_that_fails_after_the_answer_is_redelivered_and_starts_under_the_same_key`
  (`CommitFaults` on the second unit; the simulator sees two starts with
  one `Idempotency-Key`; one verdict is published),
  `No_log_line_holds_the_action` (`CapturedLogs` over the 03 and 04
  consumes, with a positive control line).
  In `VoidOnCancellationTests`, replacing
  `A_cancellation_arriving_mid_authorisation_waits_for_it_and_then_voids_it`:
  `A_cancellation_arriving_mid_start_does_not_wait_and_the_answer_is_voided`
  (gate held; `OrderCancelled` is consumed while it is held; released;
  the intent is `Cancelled` with the reference, the simulator saw one
  void, one `PaymentDeclined` and no `PaymentAuthorised` were published),
  and `A_cancellation_of_a_payment_awaiting_its_customer_voids_it_and_declines`.
- [ ] **Step 2: run; expected FAIL.**
- [ ] **Step 3: adapt the support types and any registration the
  failures name.** `EndpointConcurrencyTests` keeps ADR-218's bound,
  which now covers void and refund; its name and comment say so.
- [ ] **Step 4: run `tests/Payments.Api.Tests`; expected PASS.**
- [ ] **Step 5: commit** `test(payments): the pending intent over the
  broker`.

### Task 7: the action read

**Files:**
- Create: `Payments.Application/Intents/GetPaymentAction/GetPaymentActionQuery.cs`,
  `GetPaymentActionHandler.cs`, `PaymentActionView.cs`
- Modify: `Payments.Api/Endpoints/PaymentEndpoints.cs`,
  `Payments.Application/Intents/GetPayment/` (the admin view gains
  `ActionKind` and `ActionExpiresAt`, never the value),
  `src/Gateway/Gateway.Api/appsettings.json`
- Test: `tests/Payments.Api.Tests/PaymentActionEndpointTests.cs` (new),
  `PaymentEndpointsTests.cs`, `AuthorizationPolicyTests.cs`,
  `tests/Gateway.Api.Tests/ProxiedRouteTests.cs`

**Interfaces:**
- `GetPaymentActionQuery(Guid OrderId) : IQuery<PaymentActionView?>`;
  `PaymentActionView(string Kind, string Value,
  DateTimeOffset ExpiresAt)` with `ToString` printing no value. The
  handler takes `ICurrentUser` and `TimeProvider`; one Dapper statement
  joins `payments.PaymentOrders` and `payments.PaymentIntents` on the
  order id, with `CustomerId = @subject`, `Status = 'Pending'`,
  `ActionValue IS NOT NULL` and `ActionExpiresAt > @now`.
- Route `GET /v1/payments/{orderId:guid}/action`, named
  `GetPaymentAction`, on its own group with `RequireAuthorization()`,
  `.RetrySafe(RetrySafety.ReadOnly)` if a GET may declare it (follow
  `WriteEndpointRule`), `Cache-Control: no-store` on every answer; 200
  with the view, 404 otherwise.
- Gateway route `payments-action`: methods `GET`, path
  `/api/v1/payments/{orderId}/action`, policy and rate limiter
  `authenticated`, the cluster and transform of `payments-admin`; a
  comment in the shape of `catalog-own`'s on why no `Order` is needed.

- [ ] **Step 1: failing tests.** `PaymentActionEndpointTests`:
  `The_owner_reads_the_action_of_a_pending_payment`,
  `Another_customer_gets_404_and_not_403`,
  `An_unauthenticated_caller_gets_401`,
  `A_payment_that_is_no_longer_pending_is_not_found` (theory:
  authorised, declined, cancelled),
  `A_pending_payment_with_no_action_yet_is_not_found`,
  `An_expired_action_is_not_found`,
  `An_erased_payers_order_is_not_found`,
  `The_answer_is_never_cached`,
  `An_admin_permission_alone_does_not_read_another_customers_action`.
  `PaymentEndpointsTests`:
  `The_admin_read_shows_the_action_kind_and_never_its_value`.
  `AuthorizationPolicyTests.No_payments_endpoint_is_anonymous` extended:
  `GetPaymentAction` requires an authenticated user and carries no
  permission. `ProxiedRouteTests`:
  `An_authenticated_get_of_a_payment_action_reaches_payments_action` and
  `An_anonymous_get_of_a_payment_action_is_refused_at_the_edge`, the pair
  `catalog-own` has.
- [ ] **Step 2: run; expected FAIL** (404 from routing, missing route).
- [ ] **Step 3: implement.**
- [ ] **Step 4: run `tests/Payments.Api.Tests` and
  `tests/Gateway.Api.Tests`; expected PASS**, including
  `RouteConfigurationTests`, `HostSmokeTests` (OpenAPI) and
  `RequestExampleRuleTests`.
- [ ] **Step 5: commit** `feat(payments): the customer reads the action
  of a pending payment`.

### Task 8: the journey

**Files:**
- Modify: `tests/Platform.IntegrationTests/Journey/CompensationJourney.cs`,
  `JourneyHosts.cs` as the failures name

- [ ] **Step 1: tests.** New:
  `A_payment_that_waits_on_its_customer_lapses_and_the_order_is_cancelled_with_nothing_held`
  (ending 03, a short `PaymentTimeoutDelay`: the action is readable by
  the buyer through the gateway while pending; after the timeout the
  order is cancelled, the intent is `Cancelled`, the simulator saw one
  void). Changed:
  `Cancelling_while_the_card_is_authorising_flags_the_money_and_voids_it`
  — with Start outside the lock the cancellation no longer waits, so the
  outcome is a void and no review flag; rename it for what it now shows
  and keep a second fact for the race that still flags (the verdict
  committed before the cancellation was consumed).
- [ ] **Step 2: run the journey classes; expected FAIL on the new and the
  changed facts only.**
- [ ] **Step 3: adapt until they pass**; a failure elsewhere in the
  journey is a finding about Tasks 4 to 6, not a test to loosen.
- [ ] **Step 4: run `tests/Platform.IntegrationTests`; expected PASS.**
- [ ] **Step 5: commit** `test: the journey of a payment that waits on
  its customer`.

### Task 9: the blueprint

**Files:**
- Create: the ADR, *A payment intent may be pending on a customer
  action, and Start is called outside the order's lock, superseding
  ADR-218 and ADR-049's placement for Start*; its Appendix A row
- Modify: `03-bounded-contexts.md` (§3.2's Payments prose),
  `06-…` §6.3 (decision 2's exception, citing the marker by symbol),
  `09-messaging.md` (§9.6's Payments wait and cancellation, §9.7's
  consumer-call text), `10-api-gateway.md` §10.2 (the route count and the
  customer route), `appendix-e-reference-domain.md` (E.5's Payments
  paragraphs, E.6.1's count and row, E.6.5 if the route needs a line),
  `docs/repo-map.md` if a new directory needs an entry,
  `deploy/compose/psp-simulator/README.md` (03 and 04 now leave a pending
  payment), `docs/runbooks/order-review.md` only where it states that a
  cancellation waits for an authorisation

The ADR records decisions 1 to 7 with what each costs, and names what is
deferred: the event, the flag for a late payment, reconciliation.
ADR-218 and ADR-049 are not edited; Appendix A marks the supersession
the way it marks others.

- [ ] **Step 1: write the ADR and amend the chapters**, every count and
  name cited from its owner.
- [ ] **Step 2: run** `py -3.12 .github/comment-gate/comment_gate.py
  --base origin/main`, the messaging gate, the pipeline gate and the
  secret scan with their suites, `deploy/helm/smoke.sh`,
  `dotnet format --verify-no-changes`; **expected: clean.**
- [ ] **Step 3: commit** `docs(payments): the pending intent's ADR and
  its chapters`.

### Task 10: whole-solution verification and the pull request

- [ ] `dotnet build Platform.slnx` with no warning; `dotnet test
  Platform.slnx`; a failure outside the touch set that passes alone is a
  comment on the *Flaky tests tracker*.
- [ ] One read-only review of the branch's diff, the security review,
  one fix pass, issues for what is left (the event of decision 4 among
  them).
- [ ] The pull request by `/pr`'s helpers, its Touch set row naming every
  path; CI; merge; the task list.
