# Payments acquiring, PR 5b: the reconciliation loop

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:executing-plans to implement this plan task-by-task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Payments' worker asks the provider about a payment whose
notification never came, issues Start again for an intent the process
died on, and finds a payment made after a cancellation.

**Architecture:** `PaymentIntent` carries when it is next due a check;
`Payments.Worker` claims due intents under a lease, as Shipping's
`FulfilmentClaims` claims shipments, and dispatches one command per
intent. That command calls the provider with no transaction open and
applies the answer under the order's lock through the code a
notification is applied by. The worker gains the provider channels, the
handlers the loop dispatches and an operator switch; it still has no bus.

**Tech stack:** .NET 10, EF Core and Dapper on SQL Server,
`SwitchedPollingWorker`, the neutral provider protocol v2 against the
WireMock simulator, xUnit v3 with Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`
(sections 5, 8 and 11). The owner's rulings of 2026-12-06 narrow it: the
return of a late payment's money, the alerts and their runbooks are the
pull request after this one (5c); a reconciliation writes no row of the
notification log.

## Global constraints

- The blueprint is the specification: a chapter the code contradicts is
  amended in this pull request. A decided rule that moves is a new ADR;
  the number is the next free one on `main` when the pull request opens,
  written `ADR-N` below. `docs/superpowers/` specs are not edited.
- Prose wraps at 80 columns, code at 120, British spelling; `.cs` files
  are CRLF; a comment says why, cites its owner and runs five lines at
  most; a warning fails the build.
- Exact pins only; no new package is expected.
- Container tests are never skipped; a gate with a suite is tested and
  then run.
- A commit subject is `<type>(<scope>): <what changed>`, the type one of
  `docs`, `feat`, `fix`, `chore`, `refactor`, `test`.
- The provider is called with no transaction and no row lock held
  (ADR-235); every transition is guarded by the intent's status under the
  order's lock.
- The worker has no bus (ADR-250): what a pass stages in the outbox is
  dispatched by the API's dispatcher.

## Review focus

1. A notification and a reconciliation for one payment arriving together:
   one verdict published, never two (Task 6).
2. A cancellation landing between the provider's answer and its
   application: the answer is applied to the `Cancelled` intent as a late
   payment, not as an authorisation (Task 6).
3. Two replicas' passes: no intent is asked about twice inside one lease,
   and a pod killed mid-pass leaves a row another pass takes when the
   lease lapses (Task 5).
4. A provider that is down or whose circuit is open: the row backs off,
   the pass goes on to other channels' rows, and the host stays ready
   (Task 5).
5. A reported amount or currency that is not the intent's: nothing moves
   and an error is logged, as for a notification (Task 3).

---

### Task 1: an intent knows when it is next due a check

**Files:**
- Modify: `src/Services/Payments/Payments.Domain/Intents/PaymentIntent.cs`
- Modify: `src/Services/Payments/Payments.Infrastructure/Persistence/PaymentIntentConfiguration.cs`
- Create: a migration `AddIntentCheckSchedule` under
  `Payments.Infrastructure/Persistence/Migrations/`
- Test: `tests/Payments.Domain.Tests/` (the intent's suite),
  `tests/Payments.Api.Tests/` (the schema suite)

**Interfaces — produces:**
- `DateTimeOffset? PaymentIntent.NextCheckAt` — null means no check is
  owed.
- `bool PaymentIntent.CheckLater(DateTimeOffset next)` — moves the due
  time; false when no check is owed.
- `bool PaymentIntent.StopChecking()` — clears it.
- Columns `NextCheckAt datetimeoffset NULL`, `LockedUntil datetimeoffset
  NULL`, `CheckAttempts int NOT NULL DEFAULT 0` on
  `payments.PaymentIntents`; `LockedUntil` and `CheckAttempts` are the
  claim's and are not mapped to the aggregate. Index
  `IX_PaymentIntents_NextCheckAt` on `NextCheckAt` including
  `LockedUntil`, filtered `WHERE [NextCheckAt] IS NOT NULL`.

Rules the tests pin: `Open` sets `NextCheckAt` to `now`; `Authorise`,
`Decline`, `HoldUnreturned`, `ReportPaidAfterCancellation` and
`RecordSettledReference` clear it; `Cancel` keeps it when the intent has
a reference and clears it otherwise; `RequireAction` leaves it; the
`Authorised` and `Declined` factories leave it null. The migration sets
`NextCheckAt = CreatedAt` for rows that are `Pending`.

- [ ] Write the domain tests, one per rule above; run; expect red on the
  missing member.
- [ ] Implement; run `dotnet test tests/Payments.Domain.Tests`; expect
  green.
- [ ] Add the configuration and the migration (`dotnet ef migrations add
  AddIntentCheckSchedule`, the command in `CLAUDE.md` with Payments'
  projects); write the schema test for the columns, the filter and the
  backfill; run the database suites; expect green.
- [ ] Commit `feat(payments): an intent carries when it is next checked`.

### Task 2: one place applies what a provider says

**Files:**
- Create: `src/Services/Payments/Payments.Application/Provider/ProviderVerdict.cs`
- Modify: `.../Notifications/ApplyNotification/ApplyNotificationHandler.cs`
- Test: `tests/Payments.Application.Tests/` (new `ProviderVerdictTests`)

**Interfaces — produces:**
- `readonly record struct ReportedPayment(string Kind, decimal Amount,
  string Currency, string? Reason)` — `Kind` is one of
  `ProviderNotification`'s kinds.
- `static string ProviderVerdict.Apply(PaymentIntent intent,
  ReportedPayment reported, bool orderCancelled, DateTimeOffset now)` —
  returns a `NotificationOutcomes` value. It is
  `ApplyNotificationHandler.Apply` and `SameMoney` moved, unchanged in
  behaviour.

- [ ] Write `ProviderVerdictTests`: one case per arm of today's switch
  (the six outcomes), written against the new type; run; expect red on
  the missing type.
- [ ] Move the switch; the handler builds a `ReportedPayment` from its
  `ProviderNotification` and calls it. Run
  `tests/Payments.Application.Tests` and the notification suites of
  `tests/Payments.Api.Tests`; expect every existing test green,
  unedited.
- [ ] Commit `refactor(payments): a provider's verdict is applied in one
  place`.

### Task 3: the reconciliation of one payment

**Files:**
- Create under `src/Services/Payments/Payments.Application/Reconciliation/`:
  `ReconcilePayment/ReconcilePaymentCommand.cs`, `…Handler.cs`,
  `ApplyProviderStatus/ApplyProviderStatusCommand.cs`, `…Handler.cs`,
  `ReconciliationOutcomes.cs`, `ReconciliationSchedule.cs`
- Test: `tests/Payments.Api.Tests/Reconciliation/` (handlers on SQL
  Server, the provider the simulator on loopback, as the notification
  suites run)

**Interfaces — consumes:** `ProviderVerdict.Apply`, `NextCheckAt`
(Tasks 1 and 2); `IPaymentChannels`, `IPaymentProvider.GetAsync`,
`AuthorisePaymentCommand`, `IPaymentOrderStore.LockAsync`.

**Interfaces — produces:**
- `ReconcilePaymentCommand(Guid OrderId) : ICommand<Result<string>>,
  ISpansUnitsOfWork` — the result is a `ReconciliationOutcomes` value.
- `ApplyProviderStatusCommand(Guid OrderId, string Reference,
  ProviderPayment? Answer) : ICommand<Result<string>>`.
- `ReconciliationOutcomes`: `settled` (the intent moved), `pending`,
  `restarted` (Start issued again), `late`, `unknown` (the provider holds
  no such payment), `mismatch`, `conflict`, `stale` (the intent had
  already left the state the question was asked in), `closed` (checks
  ended with nothing found).
- `ReconciliationSchedule` — `DateTimeOffset Next(int attempts,
  DateTimeOffset now, ReconciliationPacing pacing)` on the back-off
  ladder `OutboxDispatcher` uses, capped at `pacing.MaxInterval`;
  `ReconciliationPacing(TimeSpan Interval, TimeSpan MaxInterval,
  TimeSpan CancelledGrace)` is registered by the host from its options
  (Task 5), so Application reads no configuration.

Behaviour of `ReconcilePaymentHandler`, in order:
1. Read the intent in a unit of work of its own (a small query command
   or the repository with no tracking). No intent, or `NextCheckAt` null:
   `stale`.
2. `Pending` with no reference: dispatch `AuthorisePaymentCommand` with
   the intent's order, amount and currency; `restarted`. Its own handler
   applies Start's answer.
3. Otherwise call `channels.For(intent.Channel).GetAsync(reference)`
   with no transaction open, then dispatch `ApplyProviderStatusCommand`.

Behaviour of `ApplyProviderStatusHandler`, under `orders.LockAsync`:
- The intent no longer holds that reference or owes no check: `stale`.
- Map the answer's `Status` to a `ReportedPayment`: `authorised` and
  `captured` carry `AuthorisedAmount` (captured: `CapturedAmount`) and
  the currency; `declined` and `voided` become `Declined` with
  `DeclineReasons.DeclinedByProvider`. Apply through
  `ProviderVerdict.Apply`; `applied` is `settled`, `late`, `mismatch`
  and `conflict` pass through, `repeat` and `unapplied` are `stale`.
- `pending`, or a null answer: for a `Pending` intent, `CheckLater` and
  `pending` (null: `unknown`); for a `Cancelled` one, the same until
  `ActionExpiresAt + CancelledGrace` has passed (no expiry: `CreatedAt +
  CancelledGrace`), then `StopChecking` and `closed`.
- `mismatch` and `conflict` call `CheckLater` at `MaxInterval`: a person
  is told by the log, and the loop does not spin on the row.
- No row of the notification log is written.

- [ ] Write the handler tests, one per outcome above, plus: Start is
  issued again for a `Pending` intent with no reference and the intent
  ends as the simulator answers; a `Cancelled` intent the simulator
  reports `authorised` publishes `PaymentReportedAfterCancellation`
  once; an amount that differs moves nothing. Run; expect red on the
  missing types.
- [ ] Implement both handlers and the schedule; run the suite; expect
  green.
- [ ] Commit `feat(payments): a payment is reconciled with its
  provider`.

### Task 4: the worker holds what the loop dispatches

**Files:**
- Modify: `src/Services/Payments/Payments.Application/DependencyInjection.cs`
  (`KeepNoHandler` becomes `KeepNoBusHandler`),
  `Payments.Infrastructure/DependencyInjection.cs`,
  `Payments.Worker/Program.cs`
- Modify: `tests/Payments.Worker.Tests/HostCompositionTests.cs`,
  `PaymentsWorkerFactory.cs`, `HostSmokeTests.cs`

Behaviour:
- `PaymentsHost.Worker` keeps `ICommandHandler<,>` and
  `IQueryHandler<,>` and still removes `IIntegrationEventHandler<>`,
  `ICommandMessageMapper<,>` and `IProjectionHandler<>` registrations
  that need the bus; Infrastructure's pluggables are scanned for both
  hosts where a kept handler needs them.
- `Program` calls `AddPaymentChannels`, `AddOperatorSwitchFile` and
  `AddOperatorSwitches`. `ChannelCoverageCheck` runs in the worker as in
  the API.
- The worker's settings in the test factory name the simulator channel,
  as the API's factory does.

- [ ] Rewrite the composition tests first:
  `The_worker_keeps_the_handlers_its_loops_dispatch` (resolves
  `ICommandHandler<ReconcilePaymentCommand, Result<string>>`),
  `The_worker_holds_no_bus_handler`, `The_worker_reads_the_operator_switch`
  (`OperatorSwitches` resolves and the readiness check is registered),
  and keep `The_worker_takes_no_bus_and_none_of_the_apis_loops`. Replace
  `Nothing_but_the_probes_is_served` with an assertion over
  `EndpointDataSource` that only `/health/*` is mapped (#2366). Run;
  expect red.
- [ ] Implement; the host builds under `ValidateOnBuild`; run
  `tests/Payments.Worker.Tests` and `tests/Payments.Api.Tests`'
  composition suite; expect green.
- [ ] Commit `feat(payments): the worker holds the provider channels,
  its handlers and a switch`.

### Task 5: the loop

**Files:**
- Create under `src/Services/Payments/Payments.Infrastructure/Reconciliation/`:
  `ReconciliationOptions.cs`, `ReconciliationClaims.cs`,
  `ReconciliationWorker.cs`, `ReconciliationMetrics.cs`
- Modify: `Payments.Infrastructure/DependencyInjection.cs`
  (`AddWorkerHalf`), `Retention/PaymentsRetentionService.cs` (#2366)
- Test: `tests/Payments.Worker.Tests/Reconciliation*Tests.cs`,
  `ReconciliationOptionsTests.cs`

**Interfaces — produces:**
- `ReconciliationOptions`, section `Payments:Reconciliation`,
  `IValidatableObject`, validated at start: `PendingAge` (default 2
  minutes, the age before a first check), `Tick` (15 seconds),
  `ClaimBatchSize` (10), `LeaseSeconds` (120), `Interval` (1 minute),
  `MaxInterval` (15 minutes), `CancelledGrace` (1 hour). `Validate`
  refuses a lease shorter than `ProviderHop`'s whole budget times the
  batch, and `MaxInterval` under `Interval`.
- `ReconciliationClaims.ClaimAsync(int batch, int leaseSeconds,
  DateTimeOffset now, TimeSpan pendingAge)` → rows `(Guid OrderId,
  string Channel, DateTimeOffset Lease)`; `ReleaseAsync(orderId, lease)`;
  `FailAsync(orderId, lease, now)`. SQL as `FulfilmentClaims`: `UPDLOCK,
  READPAST, ROWLOCK`, due when `NextCheckAt <= @Now` (a row never yet
  attempted: `NextCheckAt <= @Now - @PendingAge`) and the lease is null
  or lapsed; `FailAsync` adds an attempt and backs the row off on the
  ladder, guarded by the lease it was claimed under.
- `ReconciliationWorker : SwitchedPollingWorker`, `Name =
  "payments-reconciliation"`, `public Task<int> RunOnceAsync(ct)`,
  `PassFilled` true when a pass claimed a full batch.
- Meter `Payments.Reconciliation`: counter `payments.reconciliation`
  tagged `channel` and `outcome`; histogram
  `payments.reconciliation.pending.age` in seconds, recorded for an
  intent a pass settles.

Behaviour: one scope for the claim, one per row; a row's command result
releases the lease (the handler set `NextCheckAt` in its own commit); an
exception, `PaymentChannelCircuitOpenException` included, calls
`FailAsync` and the pass goes on. The retention loop gains `PassFilled`
(true when its last batch was full) and a warning when its bound ends a
pass (#2366).

- [ ] Write the tests: a due intent is claimed once and not by a second
  pass inside the lease; a lapsed lease is taken; an intent younger than
  `PendingAge` is not claimed; a pass settles a payment the simulator
  reports authorised and the outbox holds one `PaymentAuthorised`; a
  provider that answers 503 backs the row off and the next row is still
  processed; the switch named off runs no pass; the options refuse a
  short lease; the retention loop reports a filled pass. Run; expect
  red.
- [ ] Implement; run `tests/Payments.Worker.Tests`; expect green. Check
  two of the tests by mutation (the lease predicate; the `PendingAge`
  comparison) and restore.
- [ ] Commit `feat(payments): the reconciliation loop`.

### Task 6: the races

**Files:**
- Test: `tests/Payments.Worker.Tests/ReconciliationRaceTests.cs`

Twenty rounds each on a real engine, as PR 4's races run:
- a notification and `ReconcilePaymentCommand` for one payment at once:
  one `PaymentAuthorised` in the outbox, the intent `Authorised`;
- `RecordOrderCancelled` and `ReconcilePaymentCommand` at once for a
  payment the provider reports authorised: the intent ends `Cancelled`
  and either the cancellation voided it or one
  `PaymentReportedAfterCancellation` is staged, never `PaymentAuthorised`
  after the decline;
- two `ReconcilePaymentCommand`s at once: one verdict.

- [ ] Write the three tests; run; expect green on the code as built.
- [ ] Remove `orders.LockAsync` from `ApplyProviderStatusHandler`, see
  each fail, restore it.
- [ ] Commit `test(payments): reconciliation against a notification and
  a cancellation`.

### Task 7: deployment

**Files:**
- Modify: `deploy/helm/common/templates/_helpers.tpl` (the guard that
  refuses `paymentProvider.enabled` outside `payments`),
  `deploy/helm/payments-worker/values.yaml` and its templates,
  `deploy/helm/smoke.sh`, `deploy/helm/README.md`
- Modify: `deploy/compose/services/payments.yml`,
  `docker-compose.composite.yml`, `docker-compose.stress.yml`,
  `docker-compose.composite.stress.yml`
- Modify: `deploy/canary/deployables/payments-worker.json` only if the
  gate asks

Behaviour: the `payments-worker` chart renders the channel's base URL
and API-key Secret reference as `payments` does, opens egress to the
provider, sets `suspendable: true` and mounts the switches ConfigMap;
it still has no Service and no broker, so it stays off the ladder.
Compose gives the worker the default channel and waits on the
simulator. The stress overrides shorten the loop's tick.

- [ ] Add the `smoke.sh` assertions first: the worker's ConfigMap and
  Secret reference carry the channel, its NetworkPolicy opens the
  provider egress and nothing else new, `switches.off` renders the
  ConfigMap, and ADR-104's table holds a `payments-worker` row. Run
  `PYTHON="py -3.12" bash deploy/helm/smoke.sh`; expect the new
  assertions red.
- [ ] Change the charts and Compose; run the smoke, the canary suites
  and `canary.py check`, `TelemetryVolumeTests` and
  `Platform.Composite.Tests`; expect green.
- [ ] Commit `feat(deploy): the worker reaches the provider and reads a
  switch`.

### Task 8: the decision and the chapters

**Files:**
- Create: `docs/backend-architecture/adr/ADR-N-…md`
- Modify: `appendix-a-adrs.md`, `appendix-e-reference-domain.md` (E.5.6,
  E.8, the worker chart's paragraph), `docs/runbooks/` where the
  operator switches are listed, footers of the ADRs amended

ADR-N decides: the loop and what it asks about (`Pending`, and
`Cancelled` with a reference until its grace lapses); that Start is
issued again by the command that issued it; that an answer is applied by
the notification's code and writes no log row; the claim's columns on
the intent; that the worker now holds handlers and channels, amending
ADR-250; Payments' row in ADR-104's table and what switching the loop
off costs (a payment whose notification is lost waits for the saga's
timeout), amending ADR-104; what stays owed (the return of a late
payment's money, the alerts and runbooks, refunds' reconciliation).
`Amended by` footers on ADR-104, ADR-235, ADR-241, ADR-245 and ADR-250
where they name this loop as owed.

- [ ] Write the ADR and the amendments; run every gate
  (`checks.sh`), `dotnet build Platform.slnx` and `dotnet format
  --verify-no-changes`; expect clean.
- [ ] Run `dotnet test Platform.slnx`; expect green, a failure not this
  branch's rerun alone and noted on #1406.
- [ ] Commit `docs(payments): ADR-N and the chapters reconciliation
  moves`.

### Task 9: review and the pull request

- [ ] One read-only review round on the diff under `artifacts/review/`;
  fix critical to medium findings and cheap lows in place, each with a
  test seen red; file the rest.
- [ ] Rebase on `main`, renumber the ADR if its number was taken, open
  the pull request with class, touch set, wire and chapters rows; the
  owner's trailer command; check `mergeable`; one background CI wait;
  merge; close #2366's two items in its checklist; task list done.
