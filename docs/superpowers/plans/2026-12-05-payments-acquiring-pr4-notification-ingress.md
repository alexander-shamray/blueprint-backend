# Payments PR 4: the notification ingress — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: use
> superpowers:executing-plans to implement this plan task by task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a provider's signed notification moves a pending payment intent
to its verdict, once, however often and in whatever order it is delivered.

**Architecture:** `POST /v1/payments/notifications/{channel}` hands the raw
body and headers to the channel's port, which authenticates them
(`IPaymentProvider.ReadNotification`, built in #2321). The neutral
notification is applied by one command in one unit of work, under the
order's lock, with no provider call: it finds the intent by channel and
reference, refuses a repeat by a log row unique on channel and event id,
and moves the intent with the same methods Start's answer uses. A payment
reported for a cancelled intent is flagged to Ordering for a person.

**Tech stack:** .NET 10, minimal APIs, ASP.NET Core rate limiting, EF Core
and SQL Server, MassTransit over RabbitMQ, xUnit, WireMock.Net, Helm.

**Spec:**
[`2026-12-04-payments-acquiring-design.md`](../specs/2026-12-04-payments-acquiring-design.md),
sections 5 (outcome, a late payment), 6.1, 6.3, 7 (first row), 8 (the
notification log), 9 (`FlagOrderForReview`) and 11. Fourth pull request of
the series; the first three are #2314, #2321 and #2331.

## Global constraints

- `docs/change-locality.md`, `docs/style-guide.md`: prose at 80 columns,
  code at 120, British spelling, comments say why and cite their owner.
  `.cs` files are CRLF with no BOM; warnings are errors.
- ADRs are superseded, never rewritten. The new one is the next free
  number at the time of the commit (ADR-236 on `main` at b3f4b5e55);
  check `docs/backend-architecture/appendix-a-adrs.md` on `origin/main`
  again before the pull request is opened and before it is merged.
- No type, option, route or document names a country, bank or provider.
- A notification secret, a signature and a raw body are never in a log
  line, a trace attribute, a metric label or an exception message. A
  refused notification is answered without saying why.
- The ingress makes no provider call and holds no lock but the order's.
- Money moves once: two deliveries of one event, in sequence or at once,
  and a notification racing a cancellation, change the intent once.
- Changes to `Common.Contracts.*.V1` and to the neutral protocol's
  version 2 are additive.
- The saga is not changed.
- Out of scope, each a later pull request of the series: the worker host,
  reconciliation and the log's purge (PR 5); the `Captured` status and
  capture (PR 6); refund commands and refund notifications (PR 7); the
  alerts, runbooks and §13's metric rows, and the conformance image
  (PR 8).

## Decisions this plan makes

Each is the owner's to overrule before the first task starts.

1. **The simulator still sends nothing.** Static WireMock mappings cannot
   sign a callback, so a simulator that holds state and calls back is a
   program (spec 6.4). It is not built here: tests sign and post
   notifications themselves with a helper that follows
   `docs/protocols/README.md`. In Compose a payment that needs its
   customer still lapses. The program is filed as an issue and belongs
   before PR 8's conformance image.
2. **`captured` and the two refund kinds are logged and not applied.** The
   intent has no `Captured` status until PR 6 and refunds have no identity
   until PR 7. The log row's outcome is `unapplied`; the intent stays as it
   was. A one-step provider that confirms by notification is therefore not
   usable until PR 6; the reference channel is not one.
3. **A late payment is flagged and not voided here.** A cancellation of a
   pending intent already cancels the payment at the provider (ADR-235),
   so an `authorised` or `captured` notification for a `Cancelled` intent
   means the provider contradicted that. The ingress makes no provider
   call: it logs the event as `late` and sends `FlagOrderForReview` with
   the new reason `payment_after_cancellation`. The automatic void or
   refund is the worker's (PR 5).
4. **An unknown reference is answered 409 and not logged.** Start's answer
   is recorded in a second unit of work (ADR-235), so a notification can
   overtake it. 409 tells the provider side to send again; the protocol
   document gains the answer. An unknown channel, a missing secret and a
   bad signature are all 401.
5. **A decline may carry a reason.** The notification schema gains an
   optional `reason`, held to ADR-084's character set and
   `ProviderLimits.MaxReasonLength`; without one the intent records
   `declined_by_provider`.
6. **An amount or currency that differs from the intent's is not
   applied.** The row's outcome is `mismatch`, an error line names the
   order and the event, and the intent stays pending for the saga's
   clock. Likewise a verdict that contradicts a recorded one (`declined`
   after `Authorised`, or the reverse) is logged as `conflict`.
7. **Two notification secrets are valid at once.** A channel gains
   `NotificationSecretPrevious`; a signature matching either is accepted
   (spec 11).
8. **The rate limit is per channel, in the service.** A fixed window
   partitioned by the channel route value, every unconfigured name sharing
   one partition, bound from `Payments:Notifications:PermitLimit` and
   `:WindowSeconds` (defaults 600 and 60). The body cap is 64 KB.
9. **The gateway stops forwarding writes to Payments.** `payments-admin`
   matches every method today, so a `payments:admin` caller could reach
   the ingress through the edge. The route gains `"Methods": ["GET"]`;
   PR 7 adds its own route for the refund command.
10. **No Helm template changes for NetworkPolicy.** `networkPolicy.
    ingressFrom` already takes a workload by name; an adopter lists its
    connector there. The chart's README says so and a chart test renders
    a second peer.
11. **The log is kept until PR 5 purges it.** It holds neutral fields and
    no payer; `docs/personal-data.md` gets its row now.

## Review focus

- A notification that arrives twice at the same instant: both pass the
  log check unless it is made after the order's lock is taken.
- A notification against a cancellation committing at the same moment:
  exactly one of `PaymentAuthorised` and
  `PaymentDeclined(order_cancelled)` is published, and the loser is
  logged as `late` with a review row.
- A body of 64 KB and one byte, and a body that is not JSON: refused
  before the port parses anything, with 413 and 401.
- A reference that exists under another channel: not matched.
- A replayed, validly signed notification older than the window: 401,
  and no row.

## File structure

| Path | Change |
|---|---|
| `src/Services/Payments/Payments.Application/Provider/ProviderNotification.cs` | `Reason` |
| `src/Services/Payments/Payments.Infrastructure/Provider/{NotificationSignature,PaymentChannelSettings,DependencyInjection,HttpPaymentProvider}.cs` | second secret, `reason` |
| `src/Services/Payments/Payments.Domain/Notifications/PaymentNotification.cs` | new, the log row |
| `src/Services/Payments/Payments.Domain/Intents/{IPaymentIntentRepository,DeclineReasons}.cs` | lookup by reference, a reason |
| `src/Services/Payments/Payments.Application/Notifications/ApplyNotification/` | new, command, handler, outcome |
| `src/Services/Payments/Payments.Application/Notifications/{IPaymentNotificationLog,IOrderReviews}.cs` | new ports |
| `src/Services/Payments/Payments.Infrastructure/Persistence/` | configuration, log store, repository, migration `AddNotificationLog` |
| `src/Services/Payments/Payments.Infrastructure/Messaging/{Endpoints,OrderReviews}.cs` | the send to Ordering |
| `src/Services/Payments/Payments.Infrastructure/Provider/ProviderMetrics.cs` | `payments.notifications` |
| `src/Services/Payments/Payments.Api/Endpoints/NotificationEndpoints.cs`, `Program.cs` | new route, limiter |
| `src/BuildingBlocks/Common.Contracts/Ordering/V1/Commands.cs` | review reason |
| `src/Gateway/Gateway.Api/appsettings.json` | `payments-admin` is GET |
| `deploy/compose/`, `deploy/helm/` | secret, broker grant, README |
| `docs/protocols/`, `docs/secrets.md`, `docs/personal-data.md` | protocol, rows |
| `docs/backend-architecture/` | ADR-236, Appendix A, §3.2, §9.6, §10.2, Appendix E |
| `tests/` | named in each task |

---

### Task 1: two notification secrets are valid at once

**Files:**
- Modify: `Payments.Infrastructure/Provider/PaymentChannelSettings.cs`,
  `NotificationSignature.cs`, `DependencyInjection.cs`,
  `HttpPaymentProvider.cs`
- Test: `tests/Payments.Api.Tests/NeutralProtocolTests.cs`,
  `PaymentChannelsTests.cs`

**Interfaces:**
- Produces: `PaymentChannelSettings.NotificationSecretPrevious` (`string?`),
  configuration key
  `Payments:Channels:{channel}:NotificationSecretPrevious`
  (`NotificationSecretPreviousKey(channel)`);
  `NotificationSignature.Verify(ProviderNotificationRequest,
  IReadOnlyList<string> secrets, DateTimeOffset now)`.

- [ ] **Step 1: failing tests** in `NeutralProtocolTests`:
  `A_notification_signed_with_the_previous_secret_is_read`,
  `A_notification_signed_with_neither_secret_is_refused` (reason
  `Signature`), `A_previous_secret_alone_reads_nothing` (only the previous
  key configured: still accepted, the list is whatever is configured).
  In `PaymentChannelsTests`: `A_previous_secret_is_bound_from_its_key`.
- [ ] **Step 2: run** `dotnet test tests/Payments.Api.Tests --filter
  "FullyQualifiedName~NeutralProtocolTests|FullyQualifiedName~PaymentChannelsTests"`.
  Expected: the four fail to compile or fail.
- [ ] **Step 3: implement.** `Verify` computes once per secret and compares
  each with `FixedTimeEquals`, never stopping at the first match, so the
  time taken does not say which secret matched. An empty list is
  `Signature`.
- [ ] **Step 4: run** the same filter. Expected: pass.
- [ ] **Step 5: commit** `feat(payments): two notification secrets are
  valid at once`.

### Task 2: a decline's reason and the 409 answer in the protocol

**Files:**
- Modify: `Payments.Application/Provider/ProviderNotification.cs`,
  `Payments.Infrastructure/Provider/HttpPaymentProvider.cs`,
  `docs/protocols/payment-provider-v2.yaml`, `docs/protocols/README.md`
- Test: `tests/Payments.Api.Tests/NeutralProtocolTests.cs`,
  `ProtocolDocumentTests.cs`

**Interfaces:**
- Produces: `ProviderNotification(..., Guid? RefundId, string? Reason =
  null)`.

- [ ] **Step 1: failing tests:**
  `A_declined_notification_carries_its_reason`,
  `A_reason_outside_the_recordable_set_is_malformed` (a control
  character, and 101 characters),
  `A_reason_on_a_kind_that_is_not_a_decline_is_ignored`; in
  `ProtocolDocumentTests`,
  `The_webhook_documents_the_answer_for_an_unknown_reference` (the
  document's webhook has a `409`).
- [ ] **Step 2: run** the two classes. Expected: fail.
- [ ] **Step 3: implement.** `NotificationBody` gains `reason`; the check
  is `ThirdPartyText.Recordable(reason, ProviderLimits.MaxReasonLength)`.
  The schema gains the optional property and the webhook its `409`.
- [ ] **Step 4: run.** Expected: pass.
- [ ] **Step 5: commit** `feat(payments): a declined notification may say
  why`.

### Task 3: the notification log and the lookup by reference

**Files:**
- Create: `Payments.Domain/Notifications/PaymentNotification.cs`,
  `Payments.Application/Notifications/IPaymentNotificationLog.cs`,
  `Payments.Infrastructure/Persistence/PaymentNotificationConfiguration.cs`,
  `PaymentNotificationLog.cs`, migration `AddNotificationLog`
- Modify: `IPaymentIntentRepository.cs`, `PaymentIntentRepository.cs`,
  `PaymentIntentConfiguration.cs`, `PaymentsDbContext.cs`,
  `docs/personal-data.md`
- Test: `tests/Payments.Api.Tests/DatabaseSmokeTests.cs`,
  `RetentionMapTests.cs`, new `NotificationLogTests.cs`

**Interfaces:**
- Produces:
  - `PaymentNotification` — not an aggregate root (the unit of work counts
    aggregates, `TransactionBehavior`): `Channel`, `EventId`, `Reference`,
    `Kind`, `Amount`, `Currency`, `OccurredAt`, `ReceivedAt`, `OrderId`,
    `Outcome`. Outcomes, in `NotificationOutcomes`: `applied`, `repeat`,
    `unapplied`, `late`, `mismatch`, `conflict`.
  - `IPaymentNotificationLog`: `Task<bool> HoldsAsync(string channel,
    string eventId, CancellationToken ct)`, `void Add(PaymentNotification
    row)`.
  - `IPaymentIntentRepository.FindOrderAsync(string channel, string
    reference, CancellationToken ct)` returning `OrderId?`, untracked.
  - Table `payments.PaymentNotifications`: key `(Channel, EventId)`,
    `Latin1_General_BIN2` on both; index
    `IX_PaymentIntents_Channel_Reference` on `PaymentIntents`, filtered
    `Reference IS NOT NULL`.

- [ ] **Step 1: failing tests** in `NotificationLogTests` (SQL Server):
  `A_row_is_read_back_by_channel_and_event`,
  `A_second_row_for_one_event_violates_the_key`,
  `An_event_id_is_matched_by_case`,
  `An_intent_is_found_by_channel_and_reference`,
  `A_reference_under_another_channel_is_not_found`. `RetentionMapTests`
  fails by itself once the table exists.
- [ ] **Step 2: run.** Expected: compile failure.
- [ ] **Step 3: implement**, then add the migration with the command in
  `CLAUDE.md` and Payments' projects (`Payments.Infrastructure`,
  `Payments.Migrator`). The migration is additive and needs no release
  rule. Add the table's row to `docs/personal-data.md`: no personal data,
  kept until PR 5's purge.
- [ ] **Step 4: run** `dotnet test tests/Payments.Api.Tests --filter
  "FullyQualifiedName~NotificationLogTests|FullyQualifiedName~RetentionMapTests|FullyQualifiedName~DatabaseSmokeTests"`.
  Expected: pass. Run `dotnet format Platform.slnx --verify-no-changes
  --no-restore`: the generated files are CRLF, the Designer keeps its BOM.
- [ ] **Step 5: commit** `feat(payments): the notification log`.

### Task 4: a notification is applied once

**Files:**
- Create: `Payments.Application/Notifications/ApplyNotification/
  ApplyNotificationCommand.cs`, `ApplyNotificationHandler.cs`,
  `NotificationVerdict.cs`
- Modify: `Payments.Domain/Intents/DeclineReasons.cs`
  (`DeclinedByProvider = "declined_by_provider"`),
  `tests/Payments.Application.Tests/PaymentFakes.cs`
- Test: `tests/Payments.Application.Tests/ApplyNotificationHandlerTests.cs`

**Interfaces:**
- Consumes: Task 3's ports; `IPaymentOrderStore.LockAsync`;
  `PaymentIntent.Authorise`, `Decline`.
- Produces: `ApplyNotificationCommand(string Channel, ProviderNotification
  Notification) : ICommand<Result<NotificationVerdict>>`;
  `enum NotificationVerdict { Taken, UnknownReference }`. The command is
  not keyed (`IIdempotentCommand`): the log is its idempotency.

The handler, in order: `FindOrderAsync` — none is `UnknownReference`,
nothing written; `LockAsync`; `HoldsAsync` — held is `Taken`, nothing
written; `GetAsync`; then by the table, add the row, return `Taken`.

| Intent | Kind | Effect | Outcome |
|---|---|---|---|
| `Pending`, amounts equal | `authorised` | `Authorise(reference, now)` | `applied` |
| `Pending` | `declined` | `Decline(reason ?? DeclinedByProvider, now)` | `applied` |
| `Pending`, amount or currency differs | `authorised` | none, error line | `mismatch` |
| `Authorised` | `authorised` | none | `repeat` |
| `Declined` | `declined` | none | `repeat` |
| `Authorised` | `declined` | none, error line | `conflict` |
| `Declined` | `authorised` | none, error line | `conflict` |
| `Cancelled` | `declined` | none | `repeat` |
| `Cancelled` | `authorised`, `captured` | `IOrderReviews.Flag` (Task 5) | `late` |
| any | `captured` otherwise, `refund_succeeded`, `refund_failed` | none | `unapplied` |

- [ ] **Step 1: failing tests**, one per row of the table, named for the
  row (`A_pending_intent_is_authorised_by_its_notification`, …), plus
  `An_event_already_logged_changes_nothing`,
  `An_unknown_reference_writes_no_row`,
  `The_log_is_asked_after_the_lock_is_taken` (the fake records call
  order), `An_applied_decline_clears_the_action`. The late row's test
  waits for Task 5 and is written there.
- [ ] **Step 2: run** `dotnet test tests/Payments.Application.Tests
  --filter FullyQualifiedName~ApplyNotificationHandlerTests`. Expected:
  compile failure.
- [ ] **Step 3: implement.** Amounts compare after
  `PaymentAmounts.AtExponent`. Error lines name the order id, the channel
  and the event id, compiled with `LoggerMessage.Define`.
- [ ] **Step 4: run.** Expected: pass; also the whole project, for the
  architecture and opt-in rules.
- [ ] **Step 5: commit** `feat(payments): a notification is applied once`.

### Task 5: a late payment is flagged for review

**Files:**
- Create: `Payments.Application/Notifications/IOrderReviews.cs`,
  `Payments.Infrastructure/Messaging/OrderReviews.cs`
- Modify: `Common.Contracts/Ordering/V1/Commands.cs` (reason
  `PaymentAfterCancellation = "payment_after_cancellation"`),
  `Payments.Infrastructure/Messaging/Endpoints.cs`,
  `deploy/compose/rabbitmq/definitions.json` and its
  `test_check_permissions.py`, the broker grant in `deploy/helm/`,
  Appendix E.1.1 and E.5.1, §9.6's reason list
- Test: `ApplyNotificationHandlerTests.cs`,
  `tests/Payments.Api.Tests/` messaging registration and broker tests,
  `tests/Ordering.Application.Tests/FlagOrderForReviewHandlerTests.cs`

**Interfaces:**
- Produces: `IOrderReviews.Flag(OrderId order, string reason)`, staged in
  the unit's outbox the way `ErasureReporter` stages its send (ADR-094,
  ADR-190): a send to Ordering's command exchange, never a publish.

- [ ] **Step 1: establish** how Ordering's receive endpoint for
  `FlagOrderForReview` is named and whether a send to its exchange needs
  a grant beyond `write` on it (`definitions.json`, ADR-190, ADR-191).
  `FlagOrderForReviewHandler` inserts a row and reads no saga, so an
  order whose saga is gone is handled; pin that with
  `A_flag_for_an_order_with_no_saga_is_recorded` if no test says it.
- [ ] **Step 2: failing tests:**
  `A_payment_reported_for_a_cancelled_intent_is_flagged_and_logged_late`,
  `A_late_payment_delivered_twice_is_flagged_once`; the messaging gate
  (`py -3.12 .github/messaging-gate/messaging_gate.py check`) fails until
  the Appendix E row exists.
- [ ] **Step 3: implement**, with the grant and the rows.
- [ ] **Step 4: run** the handler tests, Payments' messaging tests,
  `py -3.12 deploy/compose/rabbitmq/test_check_permissions.py` and the
  messaging gate. Expected: pass.
- [ ] **Step 5: commit** `feat(payments): a payment after a cancellation
  is flagged for review`.

### Task 6: the route

**Files:**
- Create: `Payments.Api/Endpoints/NotificationEndpoints.cs`,
  `Payments.Api/Endpoints/NotificationLimits.cs`
- Modify: `Payments.Api/Program.cs`, `ProviderMetrics.cs`,
  `src/Gateway/Gateway.Api/appsettings.json`
- Test: new `tests/Payments.Api.Tests/NotificationEndpointTests.cs`;
  `AuthorizationPolicyTests.cs`, `WriteEndpointRuleTests.cs`,
  `EndpointSecurityTests.cs`; `tests/Gateway.Api.Tests/ProxiedRouteTests.cs`;
  new `tests/Payments.TestSupport/NotificationSigner.cs`

**Interfaces:**
- Consumes: `IPaymentChannels.For`, `ReadNotification`,
  `ApplyNotificationCommand`.
- Produces: route name `ReceivePaymentNotification`, `AllowAnonymous`,
  `.RetrySafe(RetrySafety.Convergent)`, body metadata of 65 536 bytes,
  rate limiter policy `payment-notifications`; counter
  `payments.notifications` (`{notification}`, tags `channel` and
  `outcome`: `taken`, `refused`, `unknown_reference`), the channel tag
  being a configured name or `unknown`;
  `NotificationSigner.Sign(string secret, DateTimeOffset at, byte[] body)`
  returning the two headers.

Answers: 204 taken; 401 unknown channel, `NotificationRejectedException`
of any reason; 409 unknown reference; 413 over the cap; 429 limited. No
answer has a body that says why.

- [ ] **Step 1: failing tests** in `NotificationEndpointTests` (the
  service fixture, SQL Server and the broker):
  `A_signed_notification_authorises_the_pending_intent_and_publishes_once`,
  `A_declined_notification_declines_it_with_the_reason`,
  `The_same_event_twice_is_taken_twice_and_applied_once`,
  `A_bad_signature_a_stale_timestamp_an_unknown_channel_and_a_channel_with_no_secret_all_answer_401_alike`
  (theory; status and empty body equal),
  `An_unknown_reference_answers_409_and_writes_no_row`,
  `A_body_over_the_cap_answers_413`,
  `A_channel_past_its_limit_answers_429_and_another_channel_is_served`,
  `No_log_line_holds_the_secret_the_signature_or_the_body`
  (`CapturedLogs`),
  `The_counter_tags_an_unconfigured_channel_as_unknown`. In the rule
  tests: the route is the one anonymous write, declared convergent; the
  floor test's lists change to say so. In `ProxiedRouteTests`:
  `A_write_under_payments_is_not_forwarded` (POST to
  `/api/v1/payments/notifications/default` with `payments:admin` is 404
  or 405 at the edge) and the admin read still is.
- [ ] **Step 2: run** the named classes. Expected: fail.
- [ ] **Step 3: implement.** The endpoint reads the body into memory
  under the cap before anything else, copies the headers, and calls the
  port with `TimeProvider.GetUtcNow()`. `UseRateLimiter` sits before the
  endpoint; the partition key is the route value when
  `PaymentChannelsSettings.Channels` holds it, else one shared key.
  `PaymentsApiFactory` configures `NotificationSecret` for `default`.
- [ ] **Step 4: run** Payments.Api.Tests and Gateway.Api.Tests whole.
  Expected: pass.
- [ ] **Step 5: commit** `feat(payments): the notification ingress`.

### Task 7: the races and the journey

**Files:**
- Test: `tests/Payments.Api.Tests/NotificationRaceTests.cs` (new),
  `tests/Platform.IntegrationTests/Journey/CompensationJourney.cs` or the
  journey class that owns the happy path

- [ ] **Step 1: write**
  `Two_deliveries_of_one_event_at_once_publish_one_verdict` (both posted
  concurrently, repeated in a loop of 20; one log row, one
  `PaymentAuthorised`),
  `A_notification_and_a_cancellation_at_once_publish_exactly_one_verdict`
  (loop of 20; either `PaymentAuthorised` with the intent `Authorised`
  and then the existing void on cancellation, or
  `PaymentDeclined(order_cancelled)` with a `late` row and a review
  command sent), and the journey fact
  `A_payment_that_waits_on_its_customer_is_approved_by_a_notification_and_the_order_is_confirmed`
  (amount ending 03, the action read, a signed notification posted to the
  Payments host, the order confirmed).
- [ ] **Step 2: run.** These pass at once if Tasks 4 to 6 are right; to
  see each fail, move the log check before the lock and run the first,
  then restore it. Record the mutation in the commit body.
- [ ] **Step 3: commit** `test(payments): the notification against its
  repeat and against a cancellation`.

### Task 8: deployment

**Files:**
- Modify: `deploy/compose/services/payments.yml`,
  `deploy/compose/docker-compose.composite.yml`,
  `deploy/helm/common/templates/_helpers.tpl`,
  `deploy/helm/payments/values.yaml`, `deploy/helm/README.md`,
  `docs/secrets.md`, `deploy/compose/psp-simulator/README.md`
- Test: the chart tests beside `deploy/helm/` that render Payments

- [ ] **Step 1: failing chart tests:** a release with
  `paymentProvider.notificationSecretRef` set renders
  `Payments__Channels__default__NotificationSecret` from the secret, and
  with `notificationSecretPreviousRef` the previous one; without either
  it renders neither; a second `ingressFrom` workload renders a second
  peer on the `http` port.
- [ ] **Step 2: implement.** Compose sets a local-development secret
  beside the provider key (§14.1's stated exception). `docs/secrets.md`
  gains the secret's row and its rotation: set previous to the old value,
  set the new one, roll, clear previous. The chart README says an
  adopter's connector is listed under `networkPolicy.ingressFrom` and
  carries the chart's `part-of` label.
- [ ] **Step 3: run** the chart tests and the pipeline gates that read
  Compose and Helm (`docs/harness-local.md` lists them). Expected: pass.
- [ ] **Step 4: commit** `feat(deploy): the notification secret reaches
  Payments`.

### Task 9: ADR-236 and the chapters

**Files:**
- Create: `docs/backend-architecture/adr/ADR-236-…md` (title: provider
  notifications enter in-cluster, authenticated by a channel signature,
  and are applied once; adding to ADR-234 and ADR-235)
- Modify: `appendix-a-adrs.md`; `03-bounded-contexts.md` §3.2;
  `09-messaging.md` §9.6 (the new reason, Payments as a sender);
  `10-api-gateway.md` §10.2; `appendix-e-reference-domain.md` (E.1.1,
  E.5.1, E.5.3, E.5.4, E.6.1, E.8)

The ADR records decisions 2 to 11 above with their costs, cites ADR-058
for the convergent declaration and ADR-030 for the one anonymous write,
and says what PR 5 to PR 8 still owe. The path-length gate limit is 170:
keep the file name inside it.

- [ ] **Step 1: write**, then run the comment, domain-name, messaging,
  path-length and locality gates named in `docs/harness-local.md`.
  Expected: pass.
- [ ] **Step 2: commit** `docs: ADR-236, provider notifications enter
  in-cluster and are applied once`.

### Task 10: whole-solution verification and the pull request

- [ ] **Step 1:** `dotnet build Platform.slnx`, `dotnet format
  Platform.slnx --verify-no-changes --no-restore`, `dotnet test
  Platform.slnx`. A failure outside the change that passes alone goes to
  the flaky tracker (#1406).
- [ ] **Step 2:** one read-only review round on the diff under
  `artifacts/review/`; fix in place what is cheap, file the rest, and
  file decision 1's simulator program.
- [ ] **Step 3:** open the pull request, add the `PR:` trailers (the
  owner's command), wait for CI once, check ADR-236 is still free, merge.
