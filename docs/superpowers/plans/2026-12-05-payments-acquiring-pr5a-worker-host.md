# Payments acquiring, PR 5a: the worker host — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: use
> superpowers:executing-plans to implement this plan task by task. Steps
> use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Payments gains a second host, `Payments.Worker`, deployed and
rolled like every other workload, whose one job in this PR is to purge
the notification log by age.

**Architecture:** One Infrastructure composed two ways by a
`PaymentsHost` value, as ADR-118 did for Notifications. The bus, the
consumers and the outbox dispatcher stay in the API; the worker opens the
database and nothing else. A workload with no inbound surface has no
canary signal, so it rolls in place, off the ladder, on an argued
exemption.

**Tech stack:** .NET 10, EF Core and Dapper on SQL Server, xunit v3,
Helm, the Python gates under `deploy/canary/` and `.github/`.

**Spec:** `docs/superpowers/specs/2026-12-04-payments-acquiring-design.md`,
sections 8, 11 and 12. This PR is the first half of the spec's "worker
host and reconciliation" step; PR 5b is the second.

## What this PR does not do

Stated so a reviewer does not look for it: no reconciliation, no claim
columns on `PaymentIntents`, no provider call from the worker, no
operator switch, no return of a late payment's money. Each is PR 5b's.
The worker therefore takes no provider configuration and no broker
account in this PR.

## Global constraints

- Prose wraps at 80 columns, code at 120; British spelling; a comment
  block is at most five lines and says why (`docs/style-guide.md`).
- `.cs` files are CRLF without a BOM; warnings are errors; exact package
  pins; no `#pragma`.
- Nothing is registered once for two hosts (ADR-226): the worker has its
  own container, configuration and database login use.
- No host migrates at start (ADR-007); the `payments` chart keeps the
  migration hook and the new chart states `migratedBy: payments`.
- ADRs are superseded or amended by a new ADR, never rewritten. The next
  free number is read from `origin/main` at Task 7 and again before the
  PR opens; ADR-244 below is a placeholder for it.
- `py -3.12` for every Python gate; `PYTHON="py -3.12"` for `smoke.sh`.
- A gate with a suite is tested, seen red, then run.

## Decisions this plan makes

1. **The worker has no bus.** What PR 5b's reconciliation stages in the
   outbox is dispatched by the API's dispatcher at its tick, since the
   commit wake is in-process only (ADR-228). A second dispatcher would
   need a broker account and egress for a host whose work is already
   minutes late. Cost if wrong: one registration and a chart capability
   in 5b.
2. **`RetentionPurgeService` stays in the API**, where it runs today.
   Moving housekeeping is not this PR's subject.
3. **The log purge is its own loop**, `PaymentsRetentionService`, as
   Shipping and Notifications have theirs; `RetentionPurgeService` is
   sealed and takes no service table.
4. **The log is kept 90 days by default**, an option. The log is the
   dedupe record and an audit trail of what a channel said; a resend
   after the purge finds the intent already moved and changes nothing.
5. **The worker rolls in place under a rolling update**, two replicas,
   off the ladder. `offLadder` today means `Recreate` (ADR-153); the
   canary gate learns a second reason, a workload that declares no
   signal.
6. **The worker factory lives in `Payments.Worker.Tests`** and names the
   host through an `extern alias`, because `Payments.TestSupport`
   already brings `Payments.Api`'s `Program` into scope.

## Review focus

- A purge pass that meets more rows than one pass may delete: it ends,
  and the next pass continues.
- A row received exactly at the window's edge: kept.
- Two worker replicas purging at once: neither faults.
- The API composed as `PaymentsHost.Api` registers exactly what it
  registered before this PR.
- A descriptor that declares no signal and is on the ladder, and one
  that is off the ladder with a signal and no `Recreate`: both refused.

---

### Task 1: The canary gate lets a workload with no signal roll in place

**Files:**
- Modify: `deploy/canary/repo_gate.py` (`_workloads_declare_what_they_receive`,
  `_ladder_reads`), `deploy/canary/README.md` (the `offLadder` row and
  checks 4 and 9)
- Test: `deploy/canary/test_repo_gate.py`

**Interfaces:**
- Produces: a descriptor may state `"signals": []` exactly when it
  states `offLadder`; `offLadder` is accepted when the chart states
  `strategy: Recreate` or the descriptor declares no signal.
  `analysis.py` is unchanged: `canary.py` already refuses `analyse` for a
  workload off the ladder.

- [ ] Step 1: write four tests: no signal and on the ladder is refused,
  naming the workload; no signal and `offLadder` passes; `offLadder`
  with a signal and no `Recreate` is still refused; no signal still owes
  an `httpExemption`.
- [ ] Step 2: run `py -3.12 -m unittest deploy.canary.test_repo_gate`;
  expected: the second test fails on "declares no signal".
- [ ] Step 3: change the two functions; the failure message for the
  first case says the workload must be taken off the ladder or declare a
  signal.
- [ ] Step 4: run the suite and `py -3.12 deploy/canary/canary.py
  check`; expected: both pass.
- [ ] Step 5: amend the README rows; commit
  `feat(canary): a workload with no signal rolls in place`.

### Task 2: Payments is composed by host

**Files:**
- Create: `src/Services/Payments/Payments.Application/PaymentsHost.cs`
- Modify: `Payments.Application/DependencyInjection.cs`,
  `Payments.Infrastructure/DependencyInjection.cs`,
  `Payments.Api/Program.cs`, `tests/Payments.TestSupport/` and any test
  that calls either method
- Test: `tests/Payments.Api.Tests/` (a new `HostCompositionTests`)

**Interfaces:**
- Produces: `public enum PaymentsHost { Api, Worker }`;
  `AddPaymentsApplication(this IServiceCollection, PaymentsHost)`;
  `AddPaymentsInfrastructure(this IServiceCollection, IConfiguration,
  PaymentsHost)`.
- The API half alone registers `AddMassTransitMessaging`,
  `AddOutboxWake<PaymentsDbContext>`, `OutboxDispatcher`,
  `RetentionPurgeService` and the outbox gauges. Everything else is
  shared. The worker half is empty until Task 4.

- [ ] Step 1: write `The_api_host_registers_what_it_did`: the hosted
  services of the built API host are, by implementation type, the set
  recorded from `main` before the change (read it from the host, write
  it into the test).
- [ ] Step 2: run it; expected: pass against `main`'s code. It is the
  pin for the refactoring, so it is seen red by removing one
  registration and restoring it.
- [ ] Step 3: add the enum and split both methods, the API branch
  written as ADR-118's is.
- [ ] Step 4: run `dotnet test tests/Payments.Api.Tests` and
  `tests/Payments.Application.Tests`; expected: green.
- [ ] Step 5: commit `refactor(payments): the service is composed by host`.

### Task 3: The worker host

**Files:**
- Create: `src/Services/Payments/Payments.Worker/Payments.Worker.csproj`
  (Web SDK, references Application, Infrastructure, `Common.Web`),
  `Program.cs` (probe, `Build(string[], HostPlacement?)`, `Run`; the
  middleware order `Shipping.Worker/Program.cs` has; health endpoints
  only; no `AddOperatorSwitchFile`)
- Create: `tests/Payments.Worker.Tests/` with `PaymentsWorkerFactory`,
  `HostSmokeTests`, `ArchitectureTests`, `HostCompositionTests`,
  `WorkerLoopTests`
- Modify: `Platform.slnx`, `tests/Payments.Api.Tests/ArchitectureTests.cs`
  (`ServiceAssemblies`), `Payments.Api.csproj`'s "the one web host"
  comment

**Interfaces:**
- Consumes: Task 2's two methods with `PaymentsHost.Worker`.
- Produces: `Worker::Program.Build`; `PaymentsWorkerFactory(string
  connectionString)`, which removes each hosted loop by implementation
  type and re-adds it as a singleton, as `ShippingWorkerFactory` does.

- [ ] Step 1: write the tests: the host starts and answers
  `/health/ready` against a migrated database; it registers no
  `IBusControl`, no `OutboxDispatcher` and no `RetentionPurgeService`;
  every `BackgroundService` it runs is an `ISwitchedWorker`; nothing
  but the two composition roots depends on Infrastructure.
- [ ] Step 2: run; expected: the project does not compile for want of
  `Payments.Worker`.
- [ ] Step 3: write the host.
- [ ] Step 4: run `dotnet test tests/Payments.Worker.Tests`; expected:
  green. `HostTableTests` in `Platform.Composite.Tests` is now red and
  stays so until Task 5.
- [ ] Step 5: commit `feat(payments): the worker host`.

### Task 4: The worker purges the notification log

**Files:**
- Create: `Payments.Infrastructure/Retention/NotificationLogOptions.cs`
  (section `Payments:NotificationLog`; `Retention`, default 90 days,
  refused under one day at start),
  `Payments.Infrastructure/Retention/PaymentsRetentionService.cs`
- Modify: `Payments.Infrastructure/DependencyInjection.cs` (worker half)
- Test: `tests/Payments.Worker.Tests/NotificationLogPurgeTests.cs`

**Interfaces:**
- Produces: `public sealed class PaymentsRetentionService :
  SwitchedPollingWorker` with `Name = "payments-retention"`, `Interval`
  one hour, `BatchSize = 500`, `MaxBatchesPerPass = 20`, `PassAtStart`
  true, and `public Task<int> PurgeAsync(CancellationToken)`. It is
  constructed with no `OperatorSwitches` (ADR-104 gives Payments none).
  One statement: delete a batch where `ReceivedAt < @Before`, read
  through `IX_PaymentNotifications_ReceivedAt`.

- [ ] Step 1: write the tests against real SQL Server: a row older than
  the window goes and a newer one stays; a row at the edge stays; a
  backlog larger than `BatchSize * MaxBatchesPerPass` loses exactly that
  many in one pass and the rest in the next; two passes run together
  delete every old row once and neither throws; a `Retention` under one
  day refuses the host.
- [ ] Step 2: run; expected: compile failure for the missing type.
- [ ] Step 3: implement. If the runtime login may not delete from the
  table, the grant is added where §7.1's grants live and the migration
  test covers it.
- [ ] Step 4: run the project's tests; expected: green.
- [ ] Step 5: commit `feat(payments): the notification log is purged by age`.

### Task 5: The image, Compose and the composite host

**Files:**
- Create: `src/Services/Payments/Payments.Worker/Dockerfile` (the
  template `Notifications.Worker/Dockerfile` is, with Payments' project
  closure)
- Modify: `.github/workflows/ci.yml` (one `images` leg under
  `filter: payments`), `deploy/compose/services/payments.yml`
  (`payments-worker`: the runtime connection string, the authority, the
  `--probe` healthcheck, `depends_on` the migrator),
  `deploy/compose/docker-compose.infra-only.yml`,
  `deploy/compose/docker-compose.composite.yml`,
  `deploy/compose/README.md`
- Modify: `src/Composite/Platform.Composite/` — `HostTable.cs`,
  `Platform.Composite.csproj` (`Aliases="PaymentsWorker"`),
  `composite.json` (the next free health port), `Dockerfile`
- Modify: `tests/Platform.Composite.Tests/CompositeWorld.cs`
  (`HostSettings`), `.github/secret-scan/allowed/` where a fixture
  literal needs a row

- [ ] Step 1: run `dotnet test tests/Platform.Composite.Tests --filter
  HostTableTests` and `py -3.12 .github/pipeline-gate/pipeline_gate.py`;
  expected: both red, naming `Payments.Worker`.
- [ ] Step 2: make each edit the failure messages name.
- [ ] Step 3: run both again, then `docker compose config` over the
  Compose files and the broker permission gate; expected: green.
- [ ] Step 4: `docker compose up payments-worker` once and read its
  health; expected: healthy, and its log shows one purge pass.
- [ ] Step 5: commit `build(payments): the worker's image and its place in Compose`.

### Task 6: The chart and the canary descriptor

**Files:**
- Create: `deploy/helm/payments-worker/` — `Chart.yaml`, `values.yaml`,
  and the one-line templates `notifications-api/templates/` has, less
  `hpa.yaml`'s use: `autoscaling.enabled: false`, `replicaCount: 2`,
  `service.enabled: false`, `ingress.enabled: false`, `broker.enabled:
  false`, `redis.enabled: false`, `suspendable: false`, the database
  under `connectionName: Payments` with `payments-database`, no
  `migratorSecretRef`, no ingress peer, and a stated
  `terminationGracePeriodSeconds`
- Create: `deploy/canary/deployables/payments-worker.json` — `signals:
  []`, `httpExemption`, `consumeExemption`, `offLadder`, `migratedBy:
  payments`, smoke `migrator: false`, `database: true`, `autoscaled:
  false`, no capability
- Modify: `deploy/helm/platform/Chart.yaml`, `deploy/helm/smoke.sh`
  (the off-ladder sections, which assume one replica under `Recreate`),
  `deploy/helm/README.md`, `deploy/helm/payments/values.yaml` and
  `Chart.yaml` wording, `deploy/canary/test_descriptor_model.py`

- [ ] Step 1: add the descriptor alone and run `canary.py check` and
  `smoke.sh`; expected: red, for the missing chart and the unpartitioned
  suite.
- [ ] Step 2: add the chart and the smoke cases: the worker renders no
  Service, no Ingress, no autoscaler, no migration Job, no canary
  Deployment and no broker reference, and a rolling update.
- [ ] Step 3: see each new smoke check red by breaking the value it
  reads, then restore it.
- [ ] Step 4: run `PYTHON="py -3.12" bash deploy/helm/smoke.sh`, the
  canary suites and `tests/Common.Web.Tests` (`RequestTimeoutTests`
  reads every chart's grace period); expected: green.
- [ ] Step 5: commit `feat(deploy): the payments-worker chart, rolled in place`.

### Task 7: The decision and the blueprint

**Files:**
- Create: `docs/backend-architecture/adr/ADR-244-…md` — Payments has a
  worker host; it is composed by `PaymentsHost`; it has no bus; a
  workload with no signal rolls in place (amending ADR-153's reading of
  `offLadder`); the notification log is purged after a configured age
  (amending ADR-241's "never purged"); what PR 5b still owes
- Modify: `appendix-a-adrs.md`; `appendix-e-reference-domain.md` (E.2.1's
  Payments row and prose, E.5.6's claiming loops only if one is added,
  E.8's configuration row for `Payments:NotificationLog`); §4.1's
  project list; §15's workload list; `docs/repo-map.md`;
  `deploy/canary/README.md` if Task 1 left anything; the ADRs that list
  charts or hosts by name are cited from ADR-244, not edited

- [ ] Step 1: read the next free ADR number from `origin/main`.
- [ ] Step 2: write the ADR and each amendment.
- [ ] Step 3: run the gates script and the link, wrap and comment
  gates; expected: green.
- [ ] Step 4: commit `docs(payments): ADR-244 and the chapters the worker moves`.

### Task 8: Verification, review and the pull request

- [ ] `dotnet build Platform.slnx` with no warning; `dotnet format
  --verify-no-changes`; `dotnet test Platform.slnx` with Docker running.
- [ ] Every Python gate suite touched, then the gates themselves.
- [ ] One review round by a read-only reviewer handed the diff under
  `artifacts/review/`; fixes in place where the rule allows, issues for
  the rest.
- [ ] Rebase on `origin/main`, recheck the ADR number and `mergeable`,
  open the PR; its body says no external reviewer ran and that PR 5b
  follows.
