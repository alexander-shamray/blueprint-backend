# Payments acquiring PR 5c: the provider's read by start key

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans to implement this plan task-by-task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A channel that can say what it holds under a start key is asked
before Start is issued again for a cancelled payment that recorded no
reference, so nothing is opened for a cancelled order only to be undone.

**Architecture:** One optional operation of protocol version 2, `GET
/v2/payments?key=`, behind an optional capability a provider may leave
unstated. `AuthorisePaymentHandler` asks it before a Start it would issue
for a cancelled intent, and the reconciliation loop reaches such an intent
through that same command. A channel without the capability behaves as it
does today.

**Tech Stack:** .NET 10, the neutral provider protocol
(`docs/protocols/payment-provider-v2.yaml`), WireMock.Net simulator
mappings, EF Core, xUnit v3 with Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`,
with the owner's decisions of 2026-12-06: the read by start key is added
to the protocol in PR 5c (#2350, #2336); 5c is this operation and its two
uses, and the return of a late payment's money, the alerts and the
runbooks are PR 5d; the operation is an addition to version 2 behind an
optional capability, not a version 3.

## Global Constraints

- `docs/protocols/README.md`, *Changing a version*: an added optional
  member is not a new version. Nothing required is added, removed or
  renamed, and no key changes how it is built.
- A provider that leaves the new capability unstated is read as not
  offering it. The four existing capabilities stay required.
- No migration. No change on the bus or to an inbound HTTP route.
- An ADR is amended by a new record and an "Amended by" footer, never
  rewritten. The record's number is the next free one on `origin/main`
  at the moment the pull request opens; this plan writes `ADR-N`.
- `.cs` files are CRLF, code wraps at 120 columns and prose at 80; a
  comment block is five lines at most and cites its owner.
- Every commit subject is `<type>(payments): …`; tests are seen red
  before the code that turns them green, and where one was not, the pull
  request says so.
- No Copilot and no Grok review. One round by a read-only reviewer
  subagent handed the diff under `artifacts/review/`.

## Review Focus

- A provider answers the read by key with a payment under another start
  key or for another amount: the adapter faults, and nothing is applied.
- The read by key faults (outage, 500): the intent is left as it was, no
  Start is issued in its place, and the redelivery or the next check asks
  again.
- A channel without the capability: every path behaves as before this
  change, Start issued again included.
- The read finds nothing while the first Start is still in flight at the
  provider: the check is not the last one unless the grace has passed, so
  a payment that appears later is still found.
- A `Pending` intent with no reference: Start is issued again as today,
  with no read first, whatever the channel offers.

## File Structure

- `docs/protocols/payment-provider-v2.yaml`, `docs/protocols/README.md`:
  the operation, the capability, the simulator's scripted endings.
- `src/Services/Payments/Payments.Application/Provider/`:
  `ProviderCapabilities`, `IPaymentProvider`.
- `src/Services/Payments/Payments.Infrastructure/Provider/HttpPaymentProvider.cs`:
  the adapter.
- `deploy/compose/psp-simulator/mappings/`: `capabilities.json`, new
  `find.json`, `find-held.json`, `find-captured.json`.
- `src/Services/Payments/Payments.Application/Intents/`:
  `OpenPayment/`, `AuthorisePayment/`.
- `src/Services/Payments/Payments.Domain/Intents/PaymentIntent.cs`,
  `Payments.Infrastructure/Reconciliation/ReconciliationClaims.cs`,
  `Payments.Application/Reconciliation/`.
- `docs/backend-architecture/adr/ADR-N-*.md`, footers on the records it
  amends, Appendix A, Appendix E where it lists the protocol's calls.

---

### Task 1: the protocol states the operation and the capability

**Files:**
- Modify: `docs/protocols/payment-provider-v2.yaml`,
  `docs/protocols/README.md`
- Test: `tests/Payments.Api.Tests/ProtocolDocumentTests.cs`

**Interfaces:**
- Produces: route `GET /v2/payments` with required query parameter `key`
  (the `Idempotency-Key` a Start was sent with), `operationId:
  findPayment`, answers `200` with `PaymentView` and `404` where the
  channel holds no payment started under the key. `Capabilities` gains
  the optional boolean `readByKey`, absent from `required`.

- [ ] **Step 1:** In `ProtocolDocumentTests`, add the row for `GET
  v2/payments` (statuses 200 and 404, body `PaymentView`) to `Table`,
  raise the count in
  `The_document_declares_exactly_the_routes_the_adapter_calls` to 7, and
  add `Capabilities_requires_the_four_and_offers_the_read_by_key`
  asserting `required` holds exactly the four existing names and
  `properties` holds `readByKey`.
- [ ] **Step 2:** Run `dotnet test tests/Payments.Api.Tests --filter
  ProtocolDocumentTests`. Expected: the three touched tests FAIL.
- [ ] **Step 3:** Write the route, the parameter and the property into
  the YAML, and into the README a paragraph under the operations saying
  the read is optional, what `404` means, and that a channel which does
  not state `readByKey` is not asked.
- [ ] **Step 4:** The document tests stay red on the adapter's route
  count until Task 2; the capability test is GREEN. Commit with Task 2.

### Task 2: the port and the adapter read by key

**Files:**
- Modify: `Payments.Application/Provider/ProviderCapabilities.cs`,
  `IPaymentProvider.cs`,
  `Payments.Infrastructure/Provider/HttpPaymentProvider.cs`, every other
  implementer of the port (`PaymentFakes.RecordingProvider` and any the
  compiler names)
- Test: `tests/Payments.Api.Tests/HttpPaymentProviderTests.cs`

**Interfaces:**
- Produces: `ProviderCapabilities(bool HoldBeforeCapture, bool
  PartialCapture, bool PartialRefund, bool Void, bool ReadByKey)`;
  `Task<ProviderPayment?> FindAsync(string key, CancellationToken ct)` on
  `IPaymentProvider`, null on `404`. `StartRequest.IdempotencyKey` is the
  key callers pass.

- [ ] **Step 1:** Tests, each against a stubbed handler as the file's
  existing ones are:
  `Capabilities_that_leave_the_read_by_key_unstated_do_not_offer_it`
  (four stated → `ReadByKey` false, no fault);
  `Capabilities_that_state_the_read_by_key_offer_it`;
  `A_find_asks_the_collection_by_the_key` (request is `GET
  v2/payments?key=start%3A{orderId}`, no `Idempotency-Key` header);
  `A_find_the_provider_holds_nothing_for_is_null` (404);
  `A_find_answered_with_another_status_is_a_fault` (500 →
  `PaymentProviderUnavailableException`, by whatever name `Unavailable`
  throws); `A_find_answered_without_a_reference_is_a_fault`.
- [ ] **Step 2:** Run the filter `HttpPaymentProviderTests`. Expected:
  compile failure on `FindAsync` and `ReadByKey`; that is this step's red.
- [ ] **Step 3:** Implement. `CapabilitiesAnswer` gains `bool? ReadByKey`
  read as `?? false`; `FindAsync` shares `GetAsync`'s reading of a
  `PaymentView` through one private method, without the check that the
  answered reference equals one asked for, since none was.
- [ ] **Step 4:** Run `HttpPaymentProviderTests` and
  `ProtocolDocumentTests`. Expected: PASS but for
  `Every_simulator_mapping_serves_a_route_the_document_declares`
  untouched and green.
- [ ] **Step 5:** Commit `feat(payments): a provider may be asked what it
  holds under a start key`.

### Task 3: the simulator answers the read

**Files:**
- Create: `deploy/compose/psp-simulator/mappings/find.json`,
  `find-held.json`, `find-captured.json`
- Modify: `mappings/capabilities.json`, `docs/protocols/README.md`
- Test: `tests/Payments.Api.Tests/NeutralProtocolTests.cs`,
  `ProtocolDocumentTests`, `SimulatorImageTests`

**Interfaces:**
- Produces: `GET /v2/payments?key=K` answers `404` by default (the
  simulator keeps no state, and a Start that never arrived holds
  nothing); a key ending `held` answers `200` authorised and one ending
  `taken` answers `200` captured, each with reference `psp_K`, 4210 EUR
  as `get.json` states. `capabilities.json` states `readByKey: true`.

- [ ] **Step 1:** `NeutralProtocolTests`:
  `A_find_of_a_key_nothing_was_started_under_is_null`,
  `A_find_answers_the_payment_started_under_the_key` (key `…held` →
  authorised, reference `psp_` + key),
  `A_find_answers_money_taken_in_one_step` (key `…taken` → captured),
  `The_simulator_offers_the_read_by_key`.
- [ ] **Step 2:** Run the filter. Expected: FAIL, 404 from no mapping or
  a wrong body.
- [ ] **Step 3:** Write the mappings, each matching method `GET`, path
  `/v2/payments` exactly and the `key` query parameter, at a priority
  above the default's. Add the two endings to the README's table of
  scripted endings.
- [ ] **Step 4:** Run `NeutralProtocolTests`, `ProtocolDocumentTests`,
  `SimulatorImageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(payments): the simulator answers a read by
  start key`.

### Task 4: a cancelled payment is asked about before it is started again

**Files:**
- Modify: `Payments.Application/Intents/OpenPayment/OpenPaymentCommand.cs`,
  `OpenPaymentHandler.cs`,
  `Intents/AuthorisePayment/AuthorisePaymentHandler.cs`
- Test: `tests/Payments.Application.Tests/OpenPaymentHandlerTests.cs`,
  `AuthorisePaymentHandlerTests.cs`

**Interfaces:**
- Produces: `OpenedPayment(string Channel, StartRequest? Start, bool
  Cancelled)`, `Cancelled` true where `Start` is for a cancelled intent.
  `AuthorisePaymentCommand`'s result becomes `Result<string>` carrying
  one of `AuthoriseOutcomes.Started`, `Acknowledged`, `NothingHeld`
  (constants in `Payments.Application.Intents.AuthorisePayment`); the
  bus consumer ignores the value.

- [ ] **Step 1:** Tests. In `OpenPaymentHandlerTests`, the existing
  cancelled test also asserts `Cancelled` true and the pending one
  false. In `AuthorisePaymentHandlerTests`:
  `A_cancelled_payment_its_provider_holds_nothing_for_is_not_started`
  (capability on, `FindAsync` null → no `StartAsync`, outcome
  `NothingHeld`);
  `A_cancelled_payment_its_provider_holds_is_started_again_to_be_undone`
  (found → `StartAsync` once under the same key, then
  `ApplyStartResultCommand`);
  `A_cancelled_payment_on_a_channel_that_cannot_be_asked_is_started_again`
  (capability off → no `FindAsync`, Start as today);
  `A_pending_payment_is_started_again_without_being_asked_about`;
  `A_find_that_faults_starts_nothing` (the exception leaves, no Start).
- [ ] **Step 2:** Run both filters. Expected: compile failure, then FAIL
  on the three new behaviours once it compiles.
- [ ] **Step 3:** Implement in `AuthorisePaymentHandler`: when
  `opened.Value.Cancelled`, read the channel's capabilities and, where
  `ReadByKey`, call `FindAsync(start.IdempotencyKey)`; null returns
  `NothingHeld`. Otherwise the path is unchanged.
- [ ] **Step 4:** Run `dotnet test tests/Payments.Application.Tests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(payments): a cancelled payment is asked
  about before Start is issued again`.

### Task 5: the loop reaches a cancelled payment with no reference

**Files:**
- Modify: `Payments.Domain/Intents/PaymentIntent.cs` (`Cancel`),
  `Payments.Infrastructure/Reconciliation/ReconciliationClaims.cs`,
  `Payments.Application/Reconciliation/ReconcilePayment/ReconcilePaymentHandler.cs`,
  `ReconciliationOutcomes.cs`, a new
  `Reconciliation/EndUnansweredChecks/EndUnansweredChecksCommand.cs` and
  handler
- Test: `tests/Payments.Domain.Tests/PaymentIntentCheckTests.cs`,
  `tests/Payments.Application.Tests/ReconcilePaymentHandlerTests.cs`,
  `EndUnansweredChecksHandlerTests.cs`,
  `tests/Payments.Worker.Tests/ReconciliationTests.cs`

**Interfaces:**
- Consumes: `AuthoriseOutcomes` from Task 4.
- Produces: `PaymentIntent.Cancel` leaves `NextCheckAt` standing for a
  `Pending` intent whether or not it holds a reference; the claim's
  predicate is `Status IN ('Pending', 'Cancelled')`;
  `EndUnansweredChecksCommand(Guid OrderId) : ICommand<Result<string>>`,
  which under the order's lock stops the checks of a `Cancelled` intent
  that still holds no reference and answers `Closed`, or `Stale`;
  `ReconciliationOutcomes.Unheld = "unheld"`.

- [ ] **Step 1:** Tests. Domain: replace
  `A_cancellation_ends_the_checks_for_a_payment_no_provider_holds` with
  `A_cancellation_keeps_the_check_owed_for_a_payment_no_answer_was_recorded_for`.
  Application, `ReconcilePaymentHandlerTests`:
  `A_cancelled_payment_nothing_is_held_for_is_unheld_and_checked_again`
  (not closing → `Unheld`, no `EndUnansweredChecksCommand`);
  `A_cancelled_payments_last_check_that_finds_nothing_ends_its_checks`
  (closing → `Closed`);
  `A_cancelled_payment_on_a_channel_that_cannot_be_asked_ends_its_checks_once_started_again`
  (outcome `Restarted`, then the reference the Start recorded makes the
  next check an ordinary one). `EndUnansweredChecksHandlerTests`: closes
  a cancelled intent with no reference; `Stale` for one that gained a
  reference, for a pending one, and for one that owes no check. Worker:
  replace the cancelled-without-reference row of
  `An_intent_no_check_can_tell_anything_about_is_never_claimed` with
  `A_cancelled_payment_with_no_reference_is_asked_about_by_its_start_key`
  (WireMock sees `GET /v2/payments?key=start:{order}` and no POST; the
  row backs off with one attempt).
- [ ] **Step 2:** Run the three suites. Expected: FAIL on each new test,
  the domain one on `NextCheckAt` being null.
- [ ] **Step 3:** Implement. `ReconcilePaymentHandler`, null reference:
  dispatch `AuthorisePaymentCommand`; `NothingHeld` maps to `Unheld`, or
  with `Closing` to the answer of `EndUnansweredChecksCommand`; any other
  success is `Restarted`. `ReconciliationSchedule.Delay` treats `Unheld`
  as it treats `Pending`.
- [ ] **Step 4:** Run the Domain, Application and Worker suites, then
  `tests/Payments.Api.Tests --filter ReconciliationRaceTests`. Expected:
  PASS.
- [ ] **Step 5:** Commit `feat(payments): the loop asks about a cancelled
  payment that recorded no reference`.

### Task 6: the record and the chapters

**Files:**
- Create: `docs/backend-architecture/adr/ADR-N-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-245-and-adr-252.md`
- Modify: an "Amended by ADR-N" footer on ADR-234 (the operations),
  ADR-235 (Start again for a cancelled intent), ADR-245 ("still answers
  `409` until reconciliation exists") and ADR-252 ("a `Cancelled` intent
  with no reference, which nothing asks about"; the claim's statuses);
  `appendix-a-adrs.md`; any chapter that lists the protocol's calls or
  the capabilities by name.

- [ ] **Step 1:** Write the record: the decision, what a channel without
  the capability keeps doing, that a notification for such an intent
  still answers `409` until the check records its reference, that
  intents cancelled before this release owe no check and gain none, and
  the alternatives refused (version 3; a required capability; asking in
  place of every Start).
- [ ] **Step 2:** Run every gate under `.github/` that runs locally, the
  path-length gate included, `dotnet format Platform.slnx
  --verify-no-changes`, `PYTHON="py -3.12" bash deploy/helm/smoke.sh`.
  Expected: clean.
- [ ] **Step 3:** Commit `docs(payments): a provider may be asked what it
  holds under a start key (ADR-N)`.

### Task 7: verification, review and the pull request

- [ ] **Step 1:** `dotnet build Platform.slnx` (0 warnings), then
  `dotnet test Platform.slnx --no-build` as one background task. A test
  that fails and passes alone on a rerun is a comment on #1406.
- [ ] **Step 2:** One review round: the branch diff written to
  `artifacts/review/pr5c-r1.diff`, read by a read-only subagent under
  the `branch-reviewer` profile. High and medium findings are fixed with
  a test first; a low one that is not cheap goes into `Low findings left
  by #<n>`.
- [ ] **Step 3:** Fetch main, take the next free ADR number, rebase,
  push, open the pull request (class and touch set as the locality gate
  reads them; no external reviewer ran), hand the owner the trailer
  command, wait on CI as one background task, merge.
- [ ] **Step 4:** After the merge: tick item 3 of #2350 and item 2 of
  #2336 with a comment saying what a channel without the capability
  still does, and leave both issues open for their other items; mark the
  task list.
