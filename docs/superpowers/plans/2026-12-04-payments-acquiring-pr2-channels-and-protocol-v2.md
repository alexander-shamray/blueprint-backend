# Payments PR 2 — channels and protocol version 2 — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans (or superpowers:subagent-driven-development)
> to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax
> for tracking.

**Goal:** The provider port takes its final shape — `StartAsync` and five
more operations, resolved by channel name — and `HttpPaymentProvider`
speaks the neutral protocol's version 2, with the simulator, the written
protocol and the ADR, while an order's journey stays what it is today.

**Architecture:** The port in `Payments.Application/Provider` is renamed
and widened; nothing new calls the new operations yet. A channel is a
named `HttpClient` registration with its own options; a resolver hands
the port for a name and the intent stores the name. The adapter moves
from `v1/authorisations` to `v2/payments`; the WireMock mappings move
with it and stay static (state and call-backs are PR 4's).

**Tech Stack:** .NET 10, `Microsoft.Extensions.Http.Resilience`, EF Core
migrations, WireMock.Net (the pinned image and package), xUnit, Shouldly,
NetArchTest; Helm and Compose for the configuration move.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`
sections 5 (Open), 6.1–6.4, 10 and 12. The sequence and the names this
plan must use are in
`docs/superpowers/plans/2026-12-04-payments-acquiring-pr1-provider-port.md`,
*The PR sequence this plan opens*.

## Global Constraints

- Port types use primitives and the port's own records; no reference to
  `Payments.Domain` (spec 6.1). `ArchitectureTests
  .The_provider_port_has_no_dependency_on_the_domain` stays green
  untouched.
- Authentication of a notification is inside the port (spec 6.1).
- A channel is registered through the `Add<Hop>()` pattern (ADR-055),
  its options validated at start (ADR-130), its name held to the
  path-segment-safe set (ADR-212) (spec 6.2).
- Every protocol write carries an idempotency key; amounts are minor
  units with an ISO currency (spec 6.3). Start's key is
  `start:{OrderId}`; Void's stays `void:{OrderId}`.
- Notification signature: HMAC-SHA256 over the timestamp and the raw
  body with the channel's secret; a five-minute window (spec 6.3).
- Provider text is held to ADR-084's set before it is recorded (spec
  6.3): every new answer field passes `ThirdPartyText` or `PathSegment`
  as the existing ones do.
- Version 1 is removed in this PR: nothing outside the repository speaks
  it (spec 6.3).
- ADRs are superseded, never rewritten. ADR-053:81 and ADR-218:20 keep
  their text; the new ADR names what replaced the symbols they cite.
- Exact pins, warnings as errors, CRLF, prose at 80 columns and code at
  120, British spelling. `py -3.12` for every script.
- No message contract changes in this PR. `messaging_gate.py` must show
  no diff in Appendix E's contract rows.

## Rulings this plan makes

1. **One PR, five commits.** Tasks 1–5 below are one commit each, in
   order; each leaves the solution green.
2. **Names.** `StartAsync(StartRequest)`, `StartResult`,
   `CaptureAsync(CaptureRequest)`, `CaptureResult`,
   `VoidAsync(VoidRequest)` (unchanged), `RefundAsync(RefundRequest)`,
   `RefundResult`, `GetAsync(string reference)`, `ProviderPayment`,
   `ReadNotification(ProviderNotificationRequest)`,
   `ProviderNotification`, `Capabilities` of type `ProviderCapabilities`.
   Resolver: `IPaymentChannels` with `IPaymentProvider For(string
   channel)` and `string Default { get; }`.
3. **Configuration.** `Payments:DefaultChannel`;
   `Payments:Channels:<name>:BaseUrl`, `:ApiKey`,
   `:NotificationSecret`, `:ReturnUrl`, `:Description`, `:Locale`. The
   reference's one channel is named `default`. `PaymentProvider:*` is
   removed with no fallback: no deployment outside this repository
   exists (ADR-062), and a start with the old keys fails validation
   naming the new ones.
4. **What the handler does with the two new Start answers before PR 3.**
   `Captured` is recorded as `Authorised` with its reference (the intent
   has no `Captured` state until PR 6). `ActionRequired` is voided at
   once and recorded as `Declined` with reason
   `provider.action_unsupported`; PR 3 replaces this branch. The
   reference simulator's default scenarios never return either.
5. **Protocol document.** `docs/protocols/payment-provider-v2.yaml`
   (OpenAPI 3.1) and `docs/protocols/README.md` holding the signing rule
   and the versioning rule. Routes exactly as spec 6.3; the capabilities
   read is `GET v2/capabilities`.
6. **The simulator stays static WireMock in this PR.** Scenario
   selection stays by the amount's last two minor digits, extended in
   Task 4's table. State, call-backs and signing are PR 4's.
7. **Rollout rule for the key.** An `AuthorisePayment` whose first
   attempt reached the provider under `authorise:{OrderId}` and is
   redelivered to the new version would open a second payment under
   `start:{OrderId}`. The release is therefore made with the provider
   kill switch open (`ProviderKillSwitch`, consumption paused) until the
   payments queue's in-flight count is zero. The rule goes in
   `docs/protocols/README.md` under *Changing a key* and in the ADR's
   Consequences; the canary descriptor is not changed.
8. **ADR number.** ADR-233, *Payment providers are named channels behind
   one port, and the neutral protocol is versioned*, adding to ADR-055
   and noting ADR-053 and ADR-218's renamed symbols. Check the number is
   still free at the time of writing.

## Review Focus

1. A channel name that is not configured reaches `For(name)` (a stored
   intent whose channel was removed from configuration): expect a
   stable, logged failure that parks the message, not a
   `NullReferenceException` or a silent use of the default. Test in
   Task 2.
2. Two channels sharing one resilience budget or one kill switch: one
   provider's outage must not open the other's breaker. Test in Task 2.
3. A notification with a valid signature but a timestamp in the future
   beyond the window, a duplicated signature header, or a body whose
   bytes differ from the signed ones by encoding only. Tests in Task 3.
4. A v2 answer with an unknown `status`, a missing `reference`, or an
   action of an unknown kind: expect `PaymentProviderUnavailableException`
   (retryable), never a recorded verdict. Tests in Task 3.
5. An amount that does not convert to whole minor units for the
   currency, on Capture and Refund as on Start: refused before any call.
   Tests in Task 3.

---

### Task 1: Rename the port to `Start*`

**Files:**
- Rename: `src/Services/Payments/Payments.Application/Provider/AuthorisationRequest.cs`
  → `StartRequest.cs`; `AuthorisationResult.cs` → `StartResult.cs`
  (`git mv`, so history follows)
- Modify: `IPaymentProvider.cs`, `HttpPaymentProvider.cs` (method name
  only), `AuthorisePaymentHandler.cs`, and every test and test-support
  file the symbols appear in: `AuthorisationResultTests.cs` (rename to
  `StartResultTests.cs`), `AuthorisePaymentHandlerTests.cs`,
  `RecordOrderCancelledHandlerTests.cs`,
  `Payments.TestSupport/PausingPaymentProvider.cs`,
  `PaymentsApiFactory.cs`, `ServiceFixture.cs`,
  `HttpPaymentProviderTests.cs`, `VoidOnCancellationTests.cs`,
  `PaymentsCommandEndpointTests.cs`, `OutboxStatsTests.cs`
- Modify: `docs/personal-data.md:103`,
  `docs/backend-architecture/09-messaging.md` and
  `appendix-e-reference-domain.md` where they cite the old symbols (the
  ADRs are left)

**Interfaces:**
- Produces: `record StartRequest(Guid OrderId, Guid PayerId, decimal
  Amount, string Currency)` with `IdempotencyKey => $"authorise:{OrderId}"`
  — the key does **not** change in this task; `abstract record
  StartResult` with `Authorised(string Reference)` and `Declined(string
  Reason)`; `Task<StartResult> StartAsync(StartRequest,
  CancellationToken)`.

- [ ] **Step 1:** `git mv` the two files; rename the types, the method
  and `PausingPaymentProvider.PauseNextAuthorisation` →
  `PauseNextStart`. No behaviour changes.
- [ ] **Step 2:** Run `dotnet build Platform.slnx`. Expected: 0
  warnings, 0 errors.
- [ ] **Step 3:** Run `dotnet test tests/Payments.Application.Tests` and
  `dotnet test tests/Payments.Api.Tests`. Expected: all pass, the same
  counts as on `main` (61 and the Api suite's count; record both before
  starting).
- [ ] **Step 4:** Run `Grep` for `AuthorisationRequest|AuthorisationResult|AuthoriseAsync`
  over `src`, `tests`, `docs` (excluding `docs/backend-architecture/adr`
  and `docs/superpowers`), `deploy`, `tools/quality-sets` excepted.
  Expected: no match.
- [ ] **Step 5:** Commit `refactor(payments): the provider port opens a
  payment with Start`.

### Task 2: Named channels

**Files:**
- Create: `Payments.Application/Provider/IPaymentChannels.cs`;
  `Payments.Infrastructure/Provider/PaymentChannelOptions.cs`,
  `PaymentChannelsOptions.cs` (and its validator),
  `PaymentChannels.cs`
- Modify: `Payments.Infrastructure/Provider/DependencyInjection.cs`
  (`AddPaymentProvider` → `AddPaymentChannels`), `ProviderHop.cs`,
  `ProviderMetrics.cs` (a `channel` tag), `ProviderAttemptCounter.cs`,
  `Messaging/ProviderKillSwitch.cs`, `Payments.Api/Program.cs:33`
- Modify: `Payments.Domain/Intents/PaymentIntent.cs` (a `Channel`
  member, set at creation), its EF configuration, and a migration
  `AddIntentChannel` (column `Channel nvarchar(64) not null`, existing
  rows `'default'`)
- Modify: `AuthorisePaymentHandler.cs` (takes `IPaymentChannels`; a new
  intent takes `Default`), `RecordOrderCancelledHandler.cs` (resolves by
  the intent's channel)
- Modify (configuration): `deploy/compose/services/payments.yml:69-71`,
  `docker-compose.composite.yml:98-99,220`, `deploy/compose/README.md`,
  `deploy/helm/payments/values.yaml:127-137`,
  `common/templates/_helpers.tpl` (the four sites the research lists),
  `_networkpolicy.tpl:125-126`, `payments/templates/capabilities.yaml`,
  `deploy/helm/README.md:190`, `deploy/helm/smoke.sh` (every
  `paymentProvider` site), `deploy/canary/deployables/payments-api.json`
  and `test_descriptor_model.py`, `docs/secrets.md:120,230`
- Test: `tests/Payments.Api.Tests/PaymentChannelsTests.cs` (new),
  `ConsumerCallRuleTests.cs:61`, `MetricsRegistrationTests.cs:240-249`,
  `HttpPaymentProviderTests.cs:588-629`, `PaymentsApiFactory.cs:51-52`,
  `tests/Platform.IntegrationTests/Journey/JourneyHosts.cs:100`,
  `Platform.Composite.Tests/CompositeWorld.cs:160,528-529`

**Interfaces:**
- Consumes: Task 1's `IPaymentProvider`.
- Produces: `IPaymentChannels { string Default { get; } IPaymentProvider
  For(string channel); }`; `For` throws
  `UnknownPaymentChannelException(string channel)` for a name with no
  registration. The named `HttpClient` for a channel is
  `"payment-channel:" + name`. Helm values: `payments.defaultChannel`
  and `payments.channels.<name>.{baseUrl,apiKeySecretRef,
  notificationSecretRef,returnUrl,description,locale}`.

- [ ] **Step 1: Write the failing tests** in `PaymentChannelsTests.cs`:
  - `A_host_with_no_channels_refuses_to_start` — message names
    `Payments:Channels`.
  - `A_default_channel_that_is_not_configured_refuses_to_start`.
  - `A_channel_name_outside_the_path_segment_set_refuses_to_start` —
    name `a/b`.
  - `A_channel_without_https_outside_development_refuses_to_start`,
    `A_channel_without_an_api_key_refuses_to_start`,
    `A_channel_without_a_notification_secret_refuses_to_start` (the
    existing URL and key rules, per channel).
  - `The_old_PaymentProvider_keys_are_refused_with_the_new_names` —
    message contains `Payments:Channels:default:BaseUrl`.
  - `For_an_unknown_channel_throws_UnknownPaymentChannelException`.
  - `Two_channels_have_separate_circuit_breakers` — two WireMock
    servers, one answering 503 until its breaker opens; the other
    channel's next call succeeds.
  - `A_new_intent_stores_the_default_channel` and
    `A_void_goes_to_the_intent's_channel_not_the_default` — two
    channels, default switched between authorise and cancel.
- [ ] **Step 2:** Run `dotnet test tests/Payments.Api.Tests --filter
  FullyQualifiedName~PaymentChannelsTests`. Expected: FAIL to compile
  (`IPaymentChannels` not defined).
- [ ] **Step 3:** Implement. One `AddHttpClient(name)` per configured
  channel carrying today's handler chain (`AddStandardResilienceHandler`
  from `ProviderHop`, `ProviderAttemptCounter`, `ProviderAnswerBuffer`,
  no redirects) — the chain is built by one private method called per
  channel, not copied. `HttpPaymentProvider` is constructed per channel
  with its client and options and is no longer registered as
  `IPaymentProvider`; `PaymentChannels` holds them by name. The kill
  switch stays one switch for the service in this PR.
- [ ] **Step 4:** Add the migration with the command in `CLAUDE.md`'s
  *Commands* (Payments' projects). Expected: one migration adding one
  column with a default constraint dropped after backfill.
- [ ] **Step 5:** Move every configuration site listed under **Files**.
- [ ] **Step 6:** Run the Payments suites and
  `dotnet test tests/Platform.IntegrationTests` (15 minutes; run it in
  the background). Expected: all pass. Run `bash deploy/helm/smoke.sh`
  as `docs/testing.md` describes. Expected: its last line reports
  success.
- [ ] **Step 7:** Commit `feat(payments): a provider is a named channel`.

### Task 3: Protocol version 2 and the remaining operations

**Files:**
- Create in `Payments.Application/Provider`: `ProviderCapabilities.cs`,
  `CaptureRequest.cs`, `CaptureResult.cs`, `RefundRequest.cs`,
  `RefundResult.cs`, `ProviderPayment.cs`,
  `ProviderNotificationRequest.cs`, `ProviderNotification.cs`,
  `ProviderAction.cs`, `NotificationRejectedException.cs`
- Modify: `IPaymentProvider.cs`, `StartRequest.cs`, `StartResult.cs`,
  `HttpPaymentProvider.cs`, `AuthorisePaymentHandler.cs` (ruling 4),
  `ProviderLimits.cs`
- Create: `Payments.Infrastructure/Provider/NotificationSignature.cs`
- Test: `tests/Payments.Api.Tests/HttpPaymentProviderTests.cs` (moved to
  v2 paths), `HttpPaymentProviderV2Tests.cs` (new operations),
  `NotificationSignatureTests.cs`,
  `tests/Payments.Application.Tests/StartResultTests.cs`,
  `AuthorisePaymentHandlerTests.cs`, the two `FakeProvider`s and
  `PausingPaymentProvider.cs`,
  `tests/Platform.IntegrationTests/Journey/FulfilmentJourney.cs:99`,
  `OrderTrace.cs:305`

**Interfaces:**
- Consumes: Task 2's per-channel options (`ReturnUrl`, `Description`,
  `Locale`, `NotificationSecret`).
- Produces (all in `Payments.Application.Provider`):
  - `StartRequest(Guid OrderId, Guid PayerId, decimal Amount, string
    Currency, string ReturnUrl, string Description, string Locale)`,
    `IdempotencyKey => $"start:{OrderId}"`.
  - `StartResult`: `Authorised(string Reference)`, `Captured(string
    Reference)`, `Declined(string Reason)`, `ActionRequired(string
    Reference, ProviderAction Action, DateTimeOffset ExpiresAt)`.
  - `ProviderAction(string Kind, string Payload)`; kinds `redirect`,
    `display`.
  - `ProviderCapabilities(bool HoldBeforeCapture, bool PartialCapture,
    bool PartialRefund, bool Void)`;
    `Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken)`.
  - `CaptureRequest(Guid OrderId, string Reference, decimal Amount,
    string Currency)`, key `capture:{OrderId}`; `CaptureResult`:
    `Captured`, `Declined(string Reason)`.
  - `RefundRequest(Guid RefundId, string Reference, decimal Amount,
    string Currency, string Reason)`, key `refund:{RefundId}`;
    `RefundResult`: `Succeeded`, `Accepted`, `Declined(string Reason)`.
  - `ProviderPayment(string Reference, string Status, decimal
    AuthorisedAmount, decimal CapturedAmount, string Currency,
    IReadOnlyList<ProviderRefund> Refunds)`; `ProviderRefund(Guid
    RefundId, string Status, decimal Amount)`;
    `Task<ProviderPayment?> GetAsync(string reference,
    CancellationToken)` (null for the provider's 404).
  - `ProviderNotificationRequest(ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string[]> Headers)`;
    `ProviderNotification(string EventId, string Reference, string Kind,
    decimal Amount, string Currency, DateTimeOffset OccurredAt)`;
    `ProviderNotification ReadNotification(ProviderNotificationRequest,
    DateTimeOffset now)` throwing `NotificationRejectedException` with a
    `Reason` of `signature`, `timestamp` or `malformed`.
- Wire (ruling 5 owns the document; these are the members the tests
  pin): request headers `Idempotency-Key`, `Authorization` as today;
  start body `{orderId, payerId, amountMinor, currency, returnUrl,
  description, locale}`; answers `{status, reference, code?, action?:
  {kind, payload}, expiresAt?}` with `status` one of `authorised`,
  `captured`, `declined`, `action_required`; notification headers
  `X-Signature-Timestamp` (Unix seconds) and `X-Signature` (lower-case
  hex of HMAC-SHA256 over `timestamp + "." + body`).

- [ ] **Step 1: Write the failing tests.**
  - `StartResultTests`: the key is `start:{id}` for the literal GUID the
    test already uses; the result names are exactly `Authorised`,
    `Captured`, `Declined`, `ActionRequired`.
  - `AuthorisePaymentHandlerTests`: `A_captured_start_is_recorded_as_
    authorised`; `An_action_required_start_is_voided_and_declined` —
    reason `provider.action_unsupported`, one `VoidAsync` with the
    reference.
  - `HttpPaymentProviderTests`: every existing case re-pointed at
    `/v2/payments` and `/v2/payments/*/void`, none removed.
  - `HttpPaymentProviderV2Tests`, one per scenario of Task 4's table for
    Start, Capture, Refund, Get and Capabilities, plus Review Focus 4
    and 5: unknown `status`, missing `reference`, unknown action kind,
    `expiresAt` absent on `action_required`, a `reference` failing
    `PathSegment`, a reason over `ProviderLimits.MaxReasonLength`, an
    amount with a fraction of a minor unit.
  - `NotificationSignatureTests`: accepts a body signed with the
    channel's secret at `now`; rejects a wrong secret (`signature`),
    a timestamp 301 seconds old and 301 seconds ahead (`timestamp`), a
    missing or repeated header (`malformed`), a body re-encoded with a
    BOM (`signature`), a non-JSON body with a valid signature
    (`malformed`); comparison is `CryptographicOperations
    .FixedTimeEquals`.
- [ ] **Step 2:** Run the three test projects' filters. Expected: FAIL
  to compile on the new types.
- [ ] **Step 3:** Implement the records, then the adapter. Each
  operation reuses the adapter's existing send-and-map path (the 409 →
  `PaymentMismatchException` rule, `ThirdPartyText`, `PathSegment`,
  `ToMinor`); a shared private method, not six copies. The v1 path and
  its records are deleted.
- [ ] **Step 4:** Implement ruling 4 in `AuthorisePaymentHandler`.
- [ ] **Step 5:** Run `dotnet build Platform.slnx` (0 warnings), the two
  Payments suites and, in the background, the journey. Expected: all
  pass — the journey only after Task 4's mappings exist, so run Tasks 3
  and 4's suites together before either commit if the journey is red
  for that reason alone, and record that in the ledger as a ruling.
- [ ] **Step 6:** Commit `feat(payments): the port's remaining
  operations over protocol version 2`.

### Task 4: The simulator's version 2 mappings

**Files:**
- Replace: `deploy/compose/psp-simulator/mappings/*.json` (the six v1
  files are deleted)
- Modify: `deploy/compose/psp-simulator/README.md`,
  `.github/workflows/ci.yml:592-595` (add
  `deploy/compose/psp-simulator/**` to the payments path filter)
- Test: `tests/Payments.Api.Tests/SimulatorMappingsTests.cs` (new),
  `SimulatorImageTests.cs` (unchanged, must stay green)

**Interfaces:**
- Produces: mappings selected by the last two digits of `amountMinor`,
  which Task 3's tests and the README's table both state:

| Ends in | Start answers | Later reads |
|---|---|---|
| anything else | `authorised`, reference `psp_{{Idempotency-Key}}` | Get: `authorised`; Capture: `captured`; Refund: `succeeded` |
| `01` | `declined`, code `card_declined` | — |
| `02` | `declined`, code `insufficient_funds` | — |
| `03` | `action_required`, kind `redirect` | Get: `pending` |
| `04` | `action_required`, kind `display` | Get: `pending` |
| `05` | 503 | — |
| `06` | `captured` (one-step) | Capture: `captured`; Refund: `succeeded` |
| `07` | `authorised` | Capture: `declined`, code `capture_expired` |
| `08` | `authorised` | Refund: `accepted` |
| `09` | 30 s delay | — |

  A reference keeps its scenario: the mapping writes the two digits into
  it (`psp_<digits>_{{Idempotency-Key}}`) and the later routes match on
  them. `GET /v2/capabilities` answers all four true.

- [ ] **Step 1: Write the failing test**
  `Every_scenario_in_the_README_table_has_a_mapping_and_no_mapping_is_
  unlisted` — parses the README's table and the mapping files' names;
  and `No_mapping_matches_a_v1_path`.
- [ ] **Step 2:** Run it. Expected: FAIL, listing the missing files.
- [ ] **Step 3:** Write the mappings and the README table.
- [ ] **Step 4:** Run `dotnet test tests/Payments.Api.Tests` and the
  journey. Expected: all pass.
- [ ] **Step 5:** Commit `feat(payments): the simulator speaks protocol
  version 2`.

### Task 5: The protocol document, the ADR and the chapters

**Files:**
- Create: `docs/protocols/payment-provider-v2.yaml`,
  `docs/protocols/README.md`,
  `docs/backend-architecture/adr/ADR-233-payment-channels-and-the-neutral-protocol.md`
- Modify: `docs/backend-architecture/appendix-a-adrs.md` (one row),
  §9.6 in `09-messaging.md` (the hop's description at `:3373,3424`),
  §13 and §15 where they name the provider's values and secret,
  `appendix-e-reference-domain.md:987,2327-2328`, `docs/repo-map.md`
  (the new directory), `docs/personal-data.md:103` (the processor row:
  what Start now sends — return URL, description, locale)
- Test: `tests/Payments.Api.Tests/ProtocolDocumentTests.cs` (new)

**Interfaces:**
- Consumes: Task 3's wire members and Task 4's routes.

- [ ] **Step 1: Write the failing test**
  `Every_route_the_adapter_calls_is_in_the_protocol_document_and_the_
  reverse` — the adapter's routes are taken from the WireMock log of
  one run of each operation, the document's from its `paths`; and
  `Every_mapping_route_is_in_the_protocol_document`.
- [ ] **Step 2:** Run it. Expected: FAIL, file not found.
- [ ] **Step 3:** Write the document: the six operations, the
  notification schema as a webhook, `Idempotency-Key` as a required
  header on every write, the error answers the adapter maps (402, 404,
  409, 5xx). Write the README: the signing rule with one worked example
  (secret, timestamp, body, expected hex — the same vector
  `NotificationSignatureTests` asserts), the versioning rule (a breaking
  change is a new version beside the old for one release, unless no
  caller exists), and *Changing a key* (ruling 7).
- [ ] **Step 4:** Write ADR-233 in the house shape (Decision, Why,
  Consequences, footer). Consequences names: `AuthorisationRequest` in
  ADR-053 and the type in ADR-218 are now `StartRequest`; `PaymentProvider:*`
  became `Payments:Channels:*`; version 1 is gone; the rollout rule.
- [ ] **Step 5:** Amend the chapters listed, citing ADR-233 and the
  document by path, never restating a value they own.
- [ ] **Step 6:** Run `py -3.12 .github/comment-gate/comment_gate.py
  --base origin/main`, the domain-name and messaging gates as `/ship`
  step 2 lists them in `docs/harness-local.md`, and the test. Expected:
  0 findings; test passes. Run `/check-links` and `/validate-blueprint`
  from a subagent, last.
- [ ] **Step 7:** Commit `docs(payments): the neutral protocol, written
  down, and ADR-233`.

## After the last task

Full verification before the PR: `dotnet build Platform.slnx` (0
warnings); `dotnet test Platform.slnx` with Docker running (the journey
in the background); `bash deploy/helm/smoke.sh`. Then the repository's
`/pr` procedure, one `branch-reviewer` round per the review rules, and
the PR body states that no external reviewer ran.
