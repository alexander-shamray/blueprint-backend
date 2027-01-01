# Repo map

**What every entry in the tree below is, and why it is shaped the way it
is.** This file is that tree's one owner: `CLAUDE.md` carries only a locator of
the documents a session reads first, and cites this file for the rest.

**It is load-bearing whenever a fact it records changes** — an entry added or
removed anywhere in the tree, a gate's shape, a service's project set, what a
`.TestSupport` library is for — and inert for a change that touches none of
them, which is what earns it a file rather than a permanent seat in every
session's context. **The trigger is deliberately not a directory list**: a
scope that names the directories somebody remembered is the same defect as a
gate whose selector stops matching the newest surface, and the tree below
records the root files, `src/` and `tests/` as much as `.github/`, `deploy/`
and `tools/`.

The short forms of the rules argued here — the unused-reference rule, Catalog
breaking the scaffold, the licence register, what a `.TestSupport` project is
— sit in [`change-locality.md`](change-locality.md)'s edge-case notes and
procedure, because each fires before anyone would think to open this file.
Each is argued in full below, and this file is the master copy of every one
of them.

## The tree

**One line per entry, because the inventory lives elsewhere.** What each
project *holds* is the job of §4.1 and of the project itself — a search for a
type's declaration under `src/` and `tests/` answers whether it exists; a
second copy here would be a second thing to reconcile, which `CLAUDE.md`'s one
rule forbids. This tree says where things are, not what is in them.

```
docs/backend-architecture/   the blueprint — README index, 01-purpose ..
                             15-cicd-deployment, appendix A (the ADR index),
                             B (licences), C (delivery plan), D (names the
                             solution does not declare)
docs/backend-architecture/adr/  one file per ADR, so two agents appending
                             one each meet only in Appendix A's table
docs/roadmap.md              estimates and a calendar laid over Appendix C —
                             closed
docs/FEATURES.md             one page of what the platform does, each line
                             citing its owner and saying where something
                             is designed and not running
docs/TECH-STACK.md           what it is built with: languages, libraries,
                             protocols, gates and practices, citing the
                             files that pin the versions
docs/pr-decision-log.md      what each PR in its range decided — closed; the
                             header names the range, and the record since is
                             commit bodies and PR bodies
docs/lessons.md              the lessons that generalise past the PR that
                             found them — closed. One level up from the log:
                             the log says what a PR decided, this says what
                             the next PR should do about it
docs/harness-boundaries.md   what the harness grants these commands and what
                             it refuses them — the deny list and its
                             residuals, and every grant wider than the
                             operation it buys. Read it before touching
                             anything under .claude/. It is managed, so a
                             new residual only this repository has goes in
                             docs/harness-local.md, never in `CLAUDE.md`
docs/harness-local.md        what the harness's commands name by role,
                             filled in for this repository: its documents,
                             /ship's checks, its residuals and its review
                             examples; its own file, never synced
docs/change-locality.md      the operating contract — the trust order, the
                             one rule, the change classes; the paths each
                             class may reach live in classes.yml, cited
docs/change-locality-plan.md the PRs that make the contract fully true
docs/ci-cost-comparison.md   what tools/ci-cost measured before and after
                             the Actions cost changes, and the decision it
                             informs
docs/churn-plan.md           where the corpus churns, measured on a named
                             commit, and the refactor sequence that reduces
                             it
docs/churn-plan-2.md         the same, measured again once that sequence
                             landed, and the comment budget's sweeps
docs/token-plan.md           where a session's tokens go, measured on a
                             named commit, and the steps that cut them
docs/token-usage.md          what tools/token-usage reported, one dated
                             section per measurement
docs/repo-map.md             this file — what every entry here is and why
                             it is shaped that way. It lists itself because
                             it is an entry in the tree it maps, and a map
                             missing one of its own entries has falsified
                             the header above rather than merely gone short
docs/style-guide.md          the prose, C# and SQL dialect both artefacts
                             are written in, and which rules the build
                             enforces rather than a reviewer
docs/testing.md              what a checkout needs that §12, Platform.slnx
                             and the workflows cannot say — which tests need
                             Docker and why they are never skipped, the
                             Python version, a gate run on its own, the
                             coverage filter. §12 keeps the strategy and
                             wins any disagreement
docs/secrets.md              how a secret reaches a pod and how each kind is
                             rotated — the operational half of §15.4 on
                             testing.md's exact terms, and §15.4 keeps the
                             inventory and wins any disagreement
docs/SECURITY.md             how to report a vulnerability in private, and what
                             is covered; GitHub finds it in docs/ by its name
docs/personal-data.md        where personal data lives — a row per holding
                             with its owner, window, erasure path and store —
                             the operational half of §11.7 on secrets.md's
                             terms, and §11.7 wins any disagreement
docs/personal-data-incident.md
                             the procedure for a personal-data incident,
                             opening on the reporting clock. Outside
                             docs/runbooks/ because no alert can point at
                             it, as ADR-053 places it
docs/commands/               the argument for each long command under
                             .claude/commands/ — why a rule is shaped as it
                             is — read when a command is disputed or edited,
                             never while it runs; the runbook wins where the
                             two differ
docs/protocols/              the wire formats spoken to a third party's
                             stand-in, one OpenAPI document each with a page
                             on what its service asks of a deployment, and a
                             README that owns what they share: the rules for
                             an address and a key, and for changing a version
                             or a key (ADR-234).
                             ProtocolDocumentTests,
                             SmsProtocolDocumentTests and
                             CarrierProtocolDocumentTests hold each adapter's
                             routes, methods and body shapes to its document
docs/runbooks/               NOT one per alert: a procedure two alerts share
                             is declared, with its reason, in check.py's
                             SHARED_RUNBOOKS. Plus a README that is
                             EXCLUDED from the pairing by name — one declared
                             exception, so a second non-runbook file has to
                             be argued for. check.py's check 9 reads §13.6's
                             and §13.9's tables and fails when they and the
                             directory disagree, but for what
                             removed-runbooks.txt lists (ADR-448)
docs/superpowers/            one frozen spec + plan per PR, written before it

TODO.md                      optional and gitignored: a link to the user's
                             one local planning file — the open pull
                             requests, the issues each closes, the order to
                             take work in, and the open issues with no pull
                             request yet; the intent behind each lives in
                             its issue. The file itself sits outside every
                             checkout, where a session in a worktree can
                             write it, and is never committed: a tracked
                             list is main's view of itself and needs a pull
                             request and a review to move, which is slower
                             than the thing it describes. The contract's §6
                             says where it lives and why,
                             .harness/agent-rules.md carries the rule that
                             keeps it current, and
                             docs/harness/working-rules.md, Issues and the
                             task list, names the helper that reads and
                             writes it
global.json                  SDK pin and test runner (§4.4)
.config/dotnet-tools.json    dotnet-ef, pinned to the EF Core version —
                             `dotnet tool restore` is the whole setup
.harness/                    the shared harness in this repository:
                             config.json is its own — the slug, the task
                             list, the documents changes share, the settings
                             it adds and its local paths — and the manifest,
                             base settings and vendored renderer a sync writes
                             are blueprint-harness's (harness-boundaries.md,
                             Managed files)
Directory.Build.props        shared MSBuild settings, ADR-019's analyser
                             policy, and §4.1's artifacts/ output location,
                             which has to be set here — the file's own Output
                             comment argues why, and what the build does to a
                             project that tries it anyway
artifacts/                   every build's output, git-ignored, in the shape
                             §4.1 draws. Not in the committed tree; listed
                             because it is the half of §4.1 that explains why
                             the walks under src/ carry no build output
Directory.Packages.props     central package management, exact pins
Platform.slnx                the solution, and the only list of its projects
.editorconfig                house style; a build input, not a hint
.github/workflows/ci.yml     the text gates tested and then run beside
                             restore/build/test in three stages and the
                             coverage report — plus `scaffold-build`, which
                             renders a service in each mode, COMPILES it and
                             runs its architecture tests, because the
                             scaffold suite reads text and an SDK in that job
                             would cost every run; `removal-build`, which
                             removes each service ADR-439 covers and builds
                             and tests what is left; and `rename-build`, which
                             renames the checkout, builds it and runs the tests
                             that start no container and the BFF's (ADR-445).
                             The job list is the file's own.
                             Unfiltered at its trigger, filtered per job inside
.github/workflows/compose.yml  smoke path-filtered by the file's own list, as
                             §15.1 says — config -q, an image build,
                             up --wait, the local Grafana's loaded rules and
                             dashboards, down -v — and a `published` job that
                             starts the same model on the images `main`
                             publishes
.github/workflows/release-gate.yml  the version `main` publishes and the
                             change's run one after the other on one Compose
                             stack, on a pull request that changes what
                             outlives a release. .github/release-gate/README.md
                             owns what it claims, and why no push runs it
.github/workflows/compose-images.yml  text-only: the Dependabot mirror of
                             the third-party images, held equal to the
                             Compose files, the broker's fixed hostname and
                             data volume, and the workflows that start SQL
                             Server before the rest; kept out of compose.yml,
                             whose filter would run the smoke for the mirror
.github/workflows/erp-simulator.yml
                             builds the ERP simulator's image, starts it and
                             asks it one question, on a change to what its
                             Dockerfile copies; no other job builds it
.github/workflows/helm.yml   path-filtered smoke on deploy/helm/** — and on
                             every input smoke.sh reads outside it. **That list
                             is not written down here on purpose**: it lives
                             once, as SOURCE_INPUTS in smoke.sh beside the
                             reads, and the gate asserts both of the
                             workflow's triggers cover it. One of the
                             workflows that reaches outside its own tree
.github/workflows/observability.yml  path-filtered check on
                             deploy/observability/** — and on every input
                             check.py reads outside it, which it declares as
                             its own SOURCE_INPUTS beside the reads and
                             asserts both triggers cover
.github/workflows/deploy.yml §15.5's canary, `workflow_dispatch` ONLY — a
                             deploy on `push` would fail on every merge for
                             want of a cluster, and a pipeline red by design
                             trains everyone to ignore it. Its `check` job DOES
                             run on pull requests, and reaches outside its
                             tree: deploy/helm/**, src/**,
                             deploy/observability/** and
                             deploy/workflow_paths/**, declared as
                             SOURCE_INPUTS in repo_gate.py. A trigger assertion cannot see a
                             read it was never told about, so a test over
                             the reads is what keeps that list complete, not
                             a more careful list
.github/workflows/gates.yml  the closure, commit, harness-drift, comment,
                             list-shape and locality gates as steps of one
                             job, each gate's verdict reported under a check of
                             the gate's own name, the duplication gate as a job
                             of its own, whose name is its check, and the
                             python-version gate in the job that runs the
                             gates' suites. It has no
                             path filter, since what each judges is a
                             property of every pull request and a filter
                             could only make it skippable. It runs on
                             `edited` for the closure and locality gates,
                             whose verdict a description edit with no push
                             behind it changes, and on `labeled` and
                             `unlabeled` for the comment gate, the one check
                             that reads a label; every run judges every
                             gate. ci.yml on any of these would rebuild the
                             solution for a change that alters nothing it
                             builds. Each gate's README owns why its judge is
                             read from the base commit
.github/workflows/merge-notify.yml  a Telegram message when a pull
                             request merges into main; a notification, not
                             a gate, so an unset credential skips it.
                             docs/secrets.md owns the credential
.github/workflows/main-red.yml  a tracker issue when a push run on main goes
                             red, or a comment on the open one (ADR-155),
                             unless one rerun of its failed jobs passes
                             or a newer run is the one heard (ADR-210,
                             narrowed for a publish by ADR-396 and ADR-400).
                             `workflow_run` names what it watches, so
                             `pipeline-gate alerts` holds that list to every
                             workflow a push to main runs. A new issue is also
                             a record on the Red main tracker, by the managed
                             .github/main-red/record.sh (ADR-342)
.github/workflows/main-red-retry.yml  managed, and here from the harness sync
                             that brings it: reruns the failed jobs of a red
                             main whose issue is open, within a bound, and
                             closes the issue on a green try, but for the
                             cases ADR-356's notes give, by the managed
                             .github/main-red/retry.sh
.github/workflows/main-red-guard.yml  `workflow_dispatch` ONLY, started by
                             /ship before it lands a pull request: the stages
                             that pull request's own run skipped, on its merge
                             commit, and the checks .github/main-red-guard/
                             lists for causes that recur (ADR-342). The
                             pipeline gate's README owns what it runs
.github/workflows/game-day.yml  the game-day suite on a change to what it
                             reads, and by `workflow_dispatch` ONLY the game
                             day itself, one runbook to a job and a stack.
                             tools/game-day/README.md owns why
.github/workflows/cluster.yml  the cluster runs on a change to the tool, a
                             chart or the rollout it runs, and
                             daily, when a red run files an issue. tools/cluster/README.md owns why
.github/workflows/phone-sign-in.yml  the phone sign-in extension's image,
                             whose build stage runs its unit suite, on a
                             change under deploy/keycloak/phone-sign-in/,
                             whose README says what runs where
.github/workflows/cache-cleanup.yml  managed: deletes the Actions caches
                             nothing will restore, a pull request's when it
                             closes and, on a push to main, those a newer
                             one replaced
.github/workflows/broker-permissions.yml  ADR-036's broker ACL, reaching
                             outside its own tree, over the paths
                             SOURCE_INPUTS declares in
                             check_permissions.py. Split from compose.yml
                             rather than added to it, because that smoke
                             pulls gigabytes and builds every image while
                             this gate reads text — and path filtering is
                             per-workflow, not per-job, so sharing one would
                             either drag the smoke onto every messaging
                             change or leave the gate blind to the code it
                             checks
.github/workflows/realm.yml  §11.3's token obligations on deploy/keycloak/**,
                             reaching outside its own tree for the realm
                             export that is its subject, the source the
                             lifetime a realm owes is READ from rather than
                             restated, and the rest of what the gate reads —
                             the list is SOURCE_INPUTS in realm_check.py,
                             which asserts the triggers cover every entry
                             and, in the other direction, that no path the
                             gate reads is missing from the list. Split from
                             compose.yml on broker-permissions.yml's
                             reasoning. Two jobs: `check` is the local half,
                             on the two triggers that carry a diff, and
                             `deployed` is the third moment — the rollout's
                             own derive-fetch-judge calls over every release
                             the canary plan names, hourly and on dispatch,
                             under the production Environment, opted in by
                             the repository variable REALM_CHECK_SCHEDULED
                             and filing a tracker issue when red. The realm a
                             rollout is about to land on is still judged from
                             deploy.yml; this is the moment between rollouts
.github/workflows/object-store.yml  §10.8's sentence that neither image
                             credential pair can list a bucket or delete,
                             asked of the deployed store (ADR-110). Two jobs:
                             `check` runs the suite on the two triggers that
                             carry a diff, and `deployed` runs the check
                             daily and on dispatch under the production
                             Environment, opted in by the repository variable
                             OBJECT_STORE_CHECK_SCHEDULED
.github/workflows/ghcr-prune.yml  runs tools/ci-cost/ghcr_prune.py (ADR-199):
                             on a schedule and after CI's push runs on `main`,
                             once the repository variable
                             GHCR_PRUNE_SCHEDULED opts both in, and on
                             dispatch, which only reports unless asked to
                             delete; a red run nobody dispatched files a
                             tracker issue, and a scheduled one comments on
                             the open one
.github/workflows/nuget-audit.yml  NuGet's audit as an error over the
                             whole solution, daily and on dispatch, filing a
                             tracker issue when red, or commenting on the
                             open one (ADR-209). Every other restore warns,
                             but ci.yml's build for a change that could move
                             a package
.github/workflows/pin-age.yml  the age of the pins moved by hand, weekly and
                             on dispatch, filing a tracker issue when one is
                             behind its releases, or commenting on the open
                             one
.github/workflows/codeql.yml  code scanning in advanced setup, the default
                             setup switched off: a pull request analyses
                             only the languages whose files it changed, read
                             by its `languages` job, and a push to main, the
                             weekly run and a dispatch analyse every one. The
                             analysis holds read grants only and uploads in
                             a job with no checkout (ADR-197). No check of it
                             is required, so a skipped language blocks nothing
.github/dependabot.yml       weekly version updates for NuGet, the Dockerfiles'
                             images and Actions, bar the managed workflows
                             that pin an action (gates.yml, setup-links.yml,
                             setup-site.yml and setup-tools.yml), whose pins
                             move with a sync; the two gates it cannot satisfy
                             skip its pull requests, and
                             harness/working-rules.md, Pull requests, says
                             why
.github/ISSUE_TEMPLATE/      the finding form the web UI's New issue page
                             offers, and config.yml switching blank issues
                             off; issue-form-gate holds its choices
.github/<gate>/              one directory per gate — licence-gate,
                             secret-scan, closure-gate, commit-gate,
                             locality-gate,
                             pipeline-gate, output-gate, comment-gate,
                             messaging-gate, plan-size-gate,
                             domain-name-gate, sql-style-gate,
                             issue-form-gate, path-length-gate,
                             adr-index-gate, duplication-gate, setup-gate,
                             list-shape-gate, python-version-gate,
                             declared-reference-gate, release-gate,
                             harness-drift — holding the gate,
                             its suite and a README. The README is the ONE
                             owner of what the gate reads and what it claims,
                             and any other mention cites it rather than
                             restating it (docs/change-locality.md §2);
                             docs/testing.md carries the invocations only.
                             secret-scan is also a library, imported by the
                             scaffold
.github/workflow-lint/       the actionlint check over .github/workflows/ — a
                             README that owns its claim, and the fixture the
                             job requires to fail. Laid out like a gate and
                             not one: the fixture is its case, though
                             `stage-gate` in ci.yml waits on the job
.github/actionlint.yaml      what that check is told to pass: a key GitHub
                             added after the pinned version, in one file
.github/pin-age/             the check pin-age.yml runs, laid out like a gate
                             and not one: its README owns the pins it reads
.github/coverage/            the domain-coverage reporter, laid out like a
                             gate — script, suite, README — and not one: it
                             reports and never fails on a figure
deploy/canary/               §15.5's rollout — the ladder as JSON, the weight
                             arithmetic and the promote/rollback verdict as
                             tested stdlib Python behind one command line,
                             cut by the reason to change (its README, Layout),
                             and one file that reads Prometheus. Its
                             suite tests the deciding; tools/cluster/ runs
                             the acting. `deployables/`
                             is one descriptor per deployable, the list the
                             workflows and the Helm smoke run read, beside
                             the canary because its row was the first
deploy/workflow_paths/       the one reader of a workflow's `paths:` filter and
                             the check that it covers a gate's inputs, which
                             the four Python gates import and `smoke.sh`
                             calls (ADR-132). Stdlib Python with a suite, run
                             by the `pipeline-gate` job
tools/ci-cost/               the Actions bill per dated window, from the
                             REST API through `gh api`; stdlib Python with
                             a suite, for docs/ci-cost-comparison.md; its
                             `--latency` (`ci_latency.py`) reports queue wait,
                             critical path and step times. Beside
                             it `ghcr_prune.py`, which shares its readers and
                             deletes what ADR-199 does not keep
tools/new-service/           §4.5's scaffold — see the notes below
tools/bff-replay/            ADR-051's rebuild — a console replaying the
                             publishers' processed outbox rows to the BFF's
                             queues alone. Its README is the procedure, since
                             every runbook here pairs with an alert; its suite is
                             the BFF's, which proves it against the consumers
tools/psp-simulator/         ADR-249's provider side for the payment
                             simulator: a console that reads its request
                             log, reports a signed verdict to Payments'
                             ingress and pins the simulator's read of it.
                             NotificationSigner lives here, so the tests
                             sign with the same copy; its suite is
                             Payments.Api.Tests, and
                             Payments.Conformance.Tests drives the simulator
                             through it (ADR-259)
tools/erp-simulator/         the neutral ERP exchange protocol's simulator, a
                             program where the other simulators are mappings
                             (§14.1); its Dockerfile and README are under
                             deploy/compose/erp-simulator/, and its suite is
                             ErpSimulator.Tests
tools/dead-letters/          the dead-letter queues' hands: list, inspect,
                             replay or discard over the Management API, a
                             dry run unless told otherwise, as the one broker
                             account that is not a service's. Stdlib Python
                             with a suite; the runbooks name it at each step
tools/game-day/              the runbooks' proof: causes each alert on the
                             Compose stack and runs the runbook's first step,
                             or causes and restores it apart for a console.
                             One script per runbook, a coverage test that
                             holds every runbook to a script or a reason;
                             stdlib Python with a suite
tools/cluster/               a throwaway Kubernetes cluster, in CI and on a
                             developer's machine: one run installs a service
                             from its own chart and rolls it by deploy.yml's
                             steps, the other installs every release, walks an
                             order, tries the network policies and restores
                             the databases; stdlib Python with a suite
tools/quality-sets/          what earlier sweeps and reviewers found, and
                             the recall of a run against it; stdlib Python
                             with a suite, for docs/token-plan.md
tools/remove-service/        the scaffold's inverse: deletes a service and
                             reverts the splices tools/new-service made, cuts
                             the shared test projects, a service's own
                             alerts (ADR-448), its gateway routes, its
                             charts and its realm and object store accounts,
                             then lists what
                             still names it; its suite renders a service,
                             removes it and compares the tree
tools/rename-product/        gives a fresh clone another product name and
                             package prefix (ADR-445), then checks that no old
                             one is left outside the list in its README; stdlib
                             Python, and its suite works the rename out over
                             this repository
tools/suite-budget/          the review helpers' suite run a module at a
                             time against a ceiling each, on Windows, where
                             CI's Linux job cannot time it; stdlib Python
                             with a suite, for docs/testing.md
tools/token-usage/           Claude Code's recorded token usage per command
                             and agent type, from local transcripts; stdlib
                             Python with a suite, for docs/token-plan.md
deploy/compose/              §14.1's model, laid out in its `README.md`: one
                             baseline and one file per deployable unit, so a
                             service's environment is a file its own PR owns.
                             `rabbitmq/` is an infrastructure image
                             that is BUILT — ADR-021's delayed-exchange
                             plugin — so its build rides on the compose smoke.
                             `images/` is never built: a Dockerfile of the
                             third-party images the files pin, which
                             Dependabot reads where it cannot follow
                             `include`, held equal by its test.
                             It also carries `definitions.json`, the
                             per-service broker accounts (ADR-036) and
                             tools/dead-letters' passwordless operator, and
                             `check_permissions.py`, which derives what each
                             may touch from the services' own source.
                             `guest` is NOT among the accounts, and the
                             mechanism matters: RabbitMQ seeds the default user
                             only on an empty database and skips it when
                             definitions are imported. The import deletes no
                             account and the database outlives the container
                             (§14.1), so a `guest` it holds stays until
                             `down -v`.
                             `redis/users.conf` is §8.1's per-service ACL
                             users, read by both Redis instances, and
                             includes the user of each service outside the
                             platform, of which `redis/outside-service.conf`
                             is the example (ADR-288).
                             `object-store/` is ADR-106's local store: the
                             S3 identities it imports (`s3.json`), the
                             policies they name (`policies/`), the
                             bucket, policies and expiry its one-shot
                             puts (`init.txt`) and the nginx edge that serves
                             `products/` with `nosniff` (`edge.conf`), all
                             of which `Platform.IntegrationTests` mounts
                             too
deploy/helm/                 §15.3's charts. `common/` is a LIBRARY chart
                             holding every template once, what one service
                             alone asks in a file of its own (ADR-451), and a
                             deployable's chart is values plus one-line includes. Where a
                             chart needs more it carries a template of its own:
                             the gateway's, for which see §15.3 and, for its
                             route switch, §10.2, or a `capabilities.yaml`,
                             which refuses values the library would render and
                             that release must not run on. `platform/` is the
                             umbrella.
                             `smoke.sh` renders every chart but the library,
                             which renders nothing, and asserts what comes
                             out — it reaches no cluster, and says so. What
                             it asks of one service's charts is a file of
                             `smoke/`, which goes with the service
deploy/observability/        §13.8's dashboards, §13.6's alert rules and
                             §13.7's k6 SLO run. TWO rule files, and the split
                             is the point: `platform-alerts.yaml` is loaded,
                             `awaiting-signal.yaml` holds the alerts whose
                             instrument nothing publishes yet and is NOT.
                             `check.py` pairs alerts with runbooks both ways,
                             and asserts the awaiting file's metrics are
                             published by NOTHING — which is what makes that
                             list self-clearing instead of a list of alerts
                             nobody ever turned on. It reaches no Prometheus
                             and does not validate rule syntax, and says so.
                             Each load run is an engine and a `journey.js`,
                             which is the shop's, and check.py holds that to
                             the routes and the series there are (ADR-450).
                             `Dockerfile` is the loaded rules and the
                             dashboards as a published image (ADR-279)
deploy/objectstore/          §10.8's permissions asked of a deployed store.
                             `provision.py` names what the production
                             Environment lacks and sets it; `store_check.py`
                             also sends the green run's heartbeat. It first
                             writes an empty sentinel under uploads/ with
                             the BFF's pair and reads it back with Catalog's,
                             both of which must be allowed, so a bucket the
                             pairs have no grant on fails (ADR-148); the
                             sentinel is left for the uploads/ expiry. It
                             then signs a delete of an absent key under each
                             prefix and a list of the bucket with each
                             credential pair, and requires AccessDenied; the
                             suite starts a local server that answers as a
                             store configured to taste. `accounts` holds
                             Compose's own store, read as files, to the
                             same pairs
deploy/keycloak/             §11's token obligations against a Keycloak realm
                             representation. `realm_check.py` decides,
                             `read_admin.py` is the one file that talks to
                             anything, and the suite is the mutations the
                             decision has to refuse. ADR-042's one predicate
                             has TWO subjects and they reach differently:
                             `realm.yml`'s `check` job judges §14.1's Compose
                             export and reaches only files — that export and
                             the `AccessTokenLifetime` the obligation is READ
                             out of rather than restated — while `deploy.yml`'s
                             rollout job judges the realm a deployment points
                             at, and `realm.yml`'s own `deployed` job judges
                             the realm every release points at between
                             rollouts (ADR-043). `--kind` has no default
                             because one obligation inverts between the two:
                             §11.2's password grant is on locally and off in a
                             deployed realm
  phone-sign-in/             ADR-303's Keycloak authenticator: a Maven
                             project, not a project of the .NET solution
                             §4.1 shapes, and nothing under src/ references
                             it. Its Dockerfile builds the JAR, running the
                             unit tests, into the Keycloak image Compose
                             builds, so its last FROM is Keycloak's pin;
                             Keycloak.PhoneSignIn.Tests drives the result

src/BuildingBlocks/
  Common.Domain/               Entity<TId>, AggregateRoot<TId>, IDomainEvent
                               and friends — no packages but the analyser
                               every Domain project has, whose
                               BannedSymbols.txt lies here
  Common.Application/          Result and Error; §6.2's dispatcher; all
                               of §6.3's behaviours; §6.5's CursorPage<T>;
                               §7.5's ports; and §8.5's marker port and its
                               scoped key carrier
  Common.Assistant/            the AI assistant's provider-neutral core,
                               referencing no package, and
  Common.Assistant.Anthropic/  its adapter over the Anthropic SDK: each a
                               NuGet package under a version of its own, and
                               no service's to reference (ADR-149); the other
                               blocks are published as one set (ADR-263)
  Common.Contracts/            §4.3's one assembly that crosses a service
                               boundary. No packages and no project references,
                               and both absences are the point — anything this
                               referenced would travel into every service
  Common.Infrastructure/       §6.3's unit of work, §7.4's migration runner,
                               §8's Redis helpers and §8.5's durable
                               idempotency marker, and §11.5's
                               client-credentials grant (ADR-052); no broker
                               package
  Common.Infrastructure.Messaging/
                               §9's outbox, inbox, consumers and the
                               retention purge over their tables and the
                               marker's, the process gauges and the
                               operator's switches (ADR-382)
  Common.Web/                  §10.4, §10.5, §10.6, §11.3, §11.4, §13.2, §13.4
                               and §13.5, and nothing else — the only building
                               block with a FrameworkReference
src/Gateway/Gateway.Api/     the edge, and the second host. One
                             ProjectReference (Common.Web), no Application and
                             no Infrastructure — §10.1 gives it no domain and
                             no database, so neither layer has anything to
                             hold. appsettings.json is the deliverable as much
                             as Program.cs is, and is under test
src/BFF/                     the third host, Web.Bff, and the one that calls
                             a peer synchronously on a request path (§9.7,
                             ADR-017) — it holds client credentials because
                             of it, as every caller of a peer does (§11.5,
                             ADR-052). Beside it, Web.Bff.Persistence and
                             Web.Bff.Migrator: ADR-051's projection is a
                             schema of its own, kept out of the host so the
                             migrator references no web host
src/Composite/               ADR-226's composite host, Platform.Composite:
                             every host in one process, each built by its
                             own Program.Build with a container of its own.
                             HostTable is the one list a new host joins,
                             composite.json the port each listens on, and
                             it references every host, which no other
                             project under src/ may. InProcessGrpc answers
                             a gRPC hop between two of them in process,
                             from what each host's endpoints map (ADR-227),
                             and ProcessTelemetry owns the spans and the
                             meters no one host can (ADR-230)
src/Services/Catalog/        §4.1's project set — Domain, Application,
                             Infrastructure, Migrator, Api. The first real
                             service, the scaffold's template, and the first
                             of the platform's gRPC servers
src/Services/Ordering/       the same set, rendered by the scaffold rather
                             than written, then given §5's Order aggregate,
                             §6.6's price projection with its withdrawal
                             watermark behind the solution's first receive
                             endpoint, and §9.6's saga with its receive
                             endpoints and the solution's only MassTransit EF
                             persistence reference, and, since ADR-052,
                             `DeliveryAddresses.Get` on a second HTTP/2-only
                             port — the address a Shipping worker reads,
                             behind a permission no person holds
tests/                       per service: .Domain.Tests, .Application.Tests,
                             .Api.Tests and .TestSupport — the last is NOT a
                             test project (§4.1). Per building block with
                             behaviour to test, one suite. Per host, one
                             suite, and the BFF's has a .TestSupport of its
                             own; Shipping.OrderingStub is a stub provider
                             beside Shipping's suites, and not a .TestSupport.
                             Common.TestSupport is the body every service's
                             fixture derives from (ADR-056), and the suites
                             services share (ADR-265).
                             Plus Platform.IntegrationTests, the only
                             suite that references every service (§4.1),
                             where §12.1 homes Common.Contracts' shape tests
                             and the journey: it references the *.TestSupport
                             of each of §3.2's services, so each host
                             runs as itself over one shared SQL Server,
                             broker and Redis pair. And
                             Platform.Composite.Tests, which fails on a web
                             host Platform.slnx holds and HostTable does
                             not, boots the composite host (ADR-226), and
                             fails on a gRPC method a host maps that has
                             no case comparing its in-process answer with
                             the wire's (ADR-227). And
                             Payments.Conformance.Tests, ADR-259's suite for
                             the neutral payment protocol: it references
                             nothing of Payments, carries a Dockerfile, and
                             its README owns what it is given and how a
                             connector is held to it.
                             Shipping.Conformance.Tests is the same for the
                             neutral carrier protocol (ADR-275), and
                             Notifications.Conformance.Tests for the SMS
                             provider protocol (ADR-285).
                             Keycloak.PhoneSignIn.Tests builds ADR-303's
                             Keycloak image, imports §14.1's realm and drives
                             the telephone sign-in's pages over HTTP, the
                             SMS simulator's journal handing it each code.
                             ExporterTimeout.cs, LoopbackGuard.cs and
                             ResolverGuard.cs are no project's:
                             Directory.Build.props links them into every test
                             project
```

**A `.TestSupport` project is not a test project (§4.1), and it exists for a
reason rather than by convention.** The reason is two suites sharing a fixture
and unable to reference each other — which is why `Catalog.TestSupport` exists
for Catalog's second consumer rather than for the service.
`Common.TestSupport` is one that exists for another reason: it is shared
across services rather than across one service's suites, as the body each
`ServiceFixture` derives from, and
[ADR-056](backend-architecture/adr/ADR-056-a-services-fixture-derives-from-one-shared-body-under-tests.md)
argues why it sits under `tests/` and not beside the building blocks.

**That is why the project type exists; it is not when a service gets one.**
The scaffold emits the library with the service (§4.5), so
`Ordering.TestSupport` arrived with Ordering and has one consumer among
Ordering's own suites, `Ordering.Api.Tests`. `Ordering.Application.Tests`
deliberately does not reference it and says so in its csproj, because §12.1
homes handler tests at that level and Ordering's that need the fixture live in
the API suite instead. A **host** is the case that gets none, so
`Gateway.Api.Tests` carries its own `TestAuthHandler` as a
**copy of Catalog's, deliberately**, as every suite that needs one does:
§4.3 permits exactly one assembly to cross a service boundary and a test
helper is not it.
`Web.Bff.TestSupport` is the exception that proves the shape — one BFF suite,
but `StubCatalog`, `StubInventory`, `StubNotifications` and `StubOrdering`
must compile the *server* half of a `.proto` whose *client* half `Web.Bff`
already compiles, and both in one assembly makes every message type a CS0436,
which ADR-019 turns into an error.
`Shipping.OrderingStub` is the sibling case and not a `.TestSupport` at all: a
library holding only the server half of Ordering's `delivery_addresses.proto`
(ADR-052), referencing nothing of Shipping's, so what it serves is the contract
rather than a Shipping type. It stands apart because a gRPC service base in
`Shipping.Infrastructure` would be a surface §3.2 says Shipping does not have;
its csproj argues the rest.

**The other thing shared as a linked file rather than as an assembly is the
same relationship one level apart.** `pricing.proto` is Catalog's, because
Catalog serves the RPC; `PricingContract.cs` is Web.Bff's, because only a
consumer can say what it needs — and `Catalog.Api.Tests` compiles it through
a `<Compile Link>` so the provider can be held to it. A file crosses no
boundary §4.3 draws, which is what keeps a test helper from becoming the
second assembly that does. **A third copy of this pattern owes the scaffold
an entry**: `tools/new-service` drops both the link and the suite that uses
it, because a contract copied to a service no consumer calls is an
expectation nobody holds.

`src/Services/` holds Inventory, Privacy, Receipts and Exchange with the same
project set, Payments with a Worker beside its Api (ADR-250), Shipping with a
Worker in place of the Api, and Notifications with no Domain and both a Worker
and an Api, the second added after its render (ADR-118). Planned, per §4.1 — do
not invent a different shape for it: `deploy/` still owes `k8s/`, and `helm/`
and `k8s/` are not alternatives: §4.1 gives `k8s/` the raw manifests "where Helm
is overkill", which is a decision no chapter has yet taken about any particular
object.

Three things sit outside that tree because §4.1 does not draw them:
`global.json`, whose SDK pin §4.1's prose relies on for the `.slnx` floor;
`.config/dotnet-tools.json`, which pins `dotnet-ef` to the EF Core version,
because a tool a major away from the runtime fails with an error that names
neither, and `MigrationToolPinTests` holds the two equal; and `src/AppHost`, the
optional Aspire host of §14.2. **Aspire is not adopted** — Compose is the
baseline (§14.1), nothing references an `Aspire.*` package, and §4.4 therefore
pins none. If it is adopted, `src/AppHost` is the only project taking
`Aspire.Hosting.*`, but each service picks up the client integrations for the
resources it consumes — so backing it out again costs a line per resource per
service, not one deletion (§14.2).

## Edges between building blocks

Every one waited for a type that could not be written without it. **An unused
project reference is a claim about the dependency graph that nothing makes
true**, which is why those of `Common.Application`, `Common.Infrastructure` and
`Common.Web` were drawn late and deliberately:

- `Common.Application → Common.Domain`. §4.2 permitted it from the start;
  what it lacked was a member naming a domain type. §7.5's
  `IDomainEventCollector` returns `IReadOnlyList<IDomainEvent>` and settled it.
- `Common.Infrastructure → Common.Application` and `Common.Domain`:
  `EfUnitOfWork` implements the first's port, and `EfDomainEventCollector`
  returns the second's `IDomainEvent`.
- `Common.Infrastructure.Messaging → Common.Infrastructure`, never the reverse
  (ADR-382), for `StagedTrace`, `SqlSchema` and the marker table the purge
  deletes from; and `→ Common.Application`, `Common.Domain` and
  `Common.Contracts`, the last two because `MessageTypeMap` selects on
  `IDomainEvent` **or** `IIntegrationEvent`.
- `Common.Web → Common.Application`, the oldest, because `ToHttpResult` maps an
  `Error` and cannot be written without one.
- `Common.Assistant.Anthropic → Common.Assistant`, drawn with the adapter
  itself, which implements the core's `IAssistantProvider` (ADR-149).

**The reference existing is not permission to start using it.** §6.3's
`TransactionBehavior` still reads `ModifiedAggregateCount` as an `int`, because
the `is IAggregateRoot` test it derives from lives in `EfUnitOfWork`, on
Infrastructure's side of §4.2 — counting behind the port is what keeps it
there. `IUnitOfWork.ExecuteRawAsync` takes `string` and `object` for the same
reason.

## Files outside the blueprint tree, and why

- **The licence gate** lives under `.github/` rather than a `build/` directory
  because it is CI-only and §4.1 draws no such tree. **Adding a package means
  adding its backticked identity to Appendix B in the same change**, or the
  gate fails the build before anything compiles; its README says what else it
  reads and refuses.
- **The secret scan** sits beside it under `.github/` on the same argument and
  runs in the same job, first — §15.1 draws "SCA + secret scan" as one node.
  Its README owns what it can and cannot find, and the README in `allowed/`
  owns what an accepted finding may say.
- **`docs/roadmap.md`** is a schedule, not a specification, and goes stale on a
  different clock. Nothing in it states a requirement. **Where it and Appendix C
  disagree, Appendix C wins**, always. Being outside the tree, no nav footer or
  index row catches its drift — `/validate-blueprint` check 10 is the only
  thing that does, which is why it is named in that command's scope.
- **`docs/pr-decision-log.md`** is beside the roadmap for the same reason —
  outside the blueprint tree, so in no index and behind no nav footer — and
  one step further: the roadmap at least has check 10, where the log is in
  the scope of **neither** `/validate-blueprint` nor `/check-links`. The one
  rule in `CLAUDE.md` is the only thing carrying it.
- **`docs/lessons.md` and `docs/harness-boundaries.md`** are the log's
  position exactly: in the scope of neither command, so the one rule carries
  them too. **Their subjects differ in what falsifies them**, which is the
  thing to know before editing either: a lesson is falsified by a
  *measurement*, so it is amended when the code it describes changes and never
  because it reads oddly; a harness boundary is falsified by *running the
  offending form*, and every entry in that file was found that way rather
  than by reasoning. Neither takes a correction argued from the file alone.
- **`docs/repo-map.md` and `docs/style-guide.md`** are that position again,
  so **this file is one of them** and the rule above is not hypothetical
  here. What falsifies them differs once more: a map entry is falsified by
  the tree it describes — read the directory, not the paragraph — and a style
  rule is falsified by the corpus, which is why `/style-pass` changes every
  site before it changes the rule.
- **`docs/testing.md`** is outside the tree on the same terms and lands
  between the two: named in `/validate-blueprint`'s scope like the roadmap,
  reached by no link check like the log. It needs **no check of its own** —
  it is the operational remainder of §12, so every claim in it is a claim
  about a chapter or about the code, and checks 1–9 reach all of them. **§12
  wins where they disagree**, exactly as Appendix C wins over the roadmap.
  The split is deliberate: a runner flag goes stale on a different clock than
  a strategy does, and a chapter that carried both would be edited for the
  wrong half. What the solution file and the workflows can say, it does not
  restate: `Platform.slnx` is the list of test projects and the workflows
  are the list of every other suite, so adding either needs no edit to it.
- **`docs/superpowers/`** is a **frozen historical record**. Each pair — a
  design spec and the plan derived from it — records how one PR was thought
  through *before* it was built. **Where one disagrees with the blueprint, the
  blueprint wins**, and the disagreement is not a defect: it is the record
  showing where the design moved during implementation. So these are
  **outside `/validate-blueprint`'s scope** and, unlike the roadmap, not named
  in it either — a drift check on a document whose whole value is being stale
  would fail on every entry by design. **Do not edit a spec or a plan to match
  the code that followed it**; amend the chapter instead. A plan may name
  files of its own that no longer exist — the sandbox-hardening plan lists
  its own original file under the retired month plan's name — so a search for
  a retired name excludes this tree rather than editing it.
- **`.remember/`** is session state, not content. Never edit it as part of a
  change.

## The scaffold

`tools/new-service/` took the opposite decision to the licence gate's, and the
difference is what each thing is. The gate is CI-only, so it lives under the CI
provider's directory. The scaffold is a developer tool that happens to be
tested in CI, so filing it under `.github/` would file it by its least
important property — **§4.1's tree gained a `tools/` entry and §4.5 documents
the script instead**, the honest fix for "the blueprint draws no such tree"
being to draw it.

**Catalog is the template, read at run time.** There is no template directory,
so there is one copy of the wiring rather than two that drift — and the
scaffold's tests render *this* repository.

**Changing Catalog can therefore break the scaffold, and the failure is loud.**
The script names exact text inside `src/Services/Catalog` and `tests/Catalog.*`
and every anchor must match exactly once. It also classifies **every** file
under those roots as template or slice and refuses to run on one it has never
seen — so a new file in Catalog is a decision the scaffold forces. If
`py -3.14 -m unittest` in `tools/new-service` goes red after a Catalog change,
reconcile the script in the same change.

**One class of breakage is silent, and only compiling the output catches it.**
The suite runs on stdlib Python with no SDK, so it renders a service and
inspects the text — it never builds one. A Catalog test using a helper the
scaffold *removes* renders into a service that does not compile with every test
green. **A change touching `tests/Catalog.*` is not verified until a scaffolded
service has been built**, which is two commands and a cleanup.

**CI does this too, in a `scaffold-build` job of its own**, so the class is
caught on the pull request rather than in six months. That does not retire the
block below: the job renders `Yankee`, with an `Xray` worker and a `Whiskey`
pure consumer beside it, and builds them after the fact, where running these locally is how you find
out before pushing — and the cleanup half exists only here, because the runner
discards its checkout.

```bash
python tools/new-service/new_service.py Yankee --port 5199
dotnet build tests/Yankee.Api.Tests/Yankee.Api.Tests.csproj
rm -rf src/Services/Yankee tests/Yankee.* deploy/compose/services/yankee.yml
git checkout -- Platform.slnx deploy/compose/ src/Composite/ .github/secret-scan/allowed/
```

**That `git checkout` reverts uncommitted work in `Platform.slnx`, in
`deploy/compose/`, in `src/Composite/` and in the allow-list, including work
you did *during* the dogfood.** A fix made because
the render exposed something — the case that actually happens — is in that
tree and is reverted by the cleanup, leaving a commit whose message describes
it and whose diff does not.

**Commit the fix before the cleanup; do not copy the file aside and restore
it.** Copying back is the obvious repair and it is wrong, because by then the
file also holds what the scaffold wrote — restoring it returns the
`| Yankee API |` row along with the fix, and that is how probe output reaches a
commit. `git add -p` the intentional hunks and commit them, then run the
`git checkout` against what is left.

**Start only when those paths hold nothing uncommitted, because the cleanup
cannot tell whose an edit is.** In a worktree shared by agents working
disjoint paths (`docs/change-locality.md` §4), another agent's uncommitted
edit under `deploy/compose/`, `src/Composite/` or the allow-list is reverted
with the render.
`git status --short` over the cleanup's paths, before the render, must print
nothing; anything it lists waits to be committed by whoever made it.

**A rendered service carries credential-shaped literals, and the scaffold
writes their allow-list entries itself.** §15.1's secret scan reads the
working tree, so a render with no `.github/secret-scan/allowed/`
entries beside it could not be committed at all. The scaffold **loads the
real scanner**, runs it over what it has just rendered, and appends one
`path | rule | fingerprint | reason` line per distinct finding. The
fingerprints are the gate's own: a scaffold computing them would be a second
implementation of which substring each rule matches, and a fingerprint
matching nothing is a stale entry the scanner fails the build on. **It writes
nothing where `.github/` is absent**, which is the scaffold suite's synthetic
root — a degraded path that suite therefore cannot assert — and refuses a
root that has `.github/` but no scanner in it.

The scaffold edits tracked files as well as creating its own — the solution
file, the compose tree, ADR-226's composite host and the allow-list, which is
why the `git checkout` above names all four — so that cleanup is part of the
procedure rather than tidying after it. **Commit before dogfooding**, though,
if the PR itself changes `Platform.slnx`, `deploy/compose/`, `src/Composite/`
or that allow-list — the cleanup reverts the tree's own changes.

**The probe is `Yankee` at 5199, and must not be a real service's name.** The
create refuses a taken name and port, and the `rm -rf`, followed literally
against a real service's name, deletes the service. `Yankee` is one of the
probes the scaffold's own suite uses, chosen because a probe cannot quietly
become a service later.
