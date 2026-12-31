# Testing

**What a checkout needs to know that neither §12, `Platform.slnx` nor the
workflows can tell it.**
[§12](backend-architecture/12-test-strategy.md) is the strategy — the pyramid,
the TDD cycle, what each level is for and what not to test. The solution file
is the list of test projects, and the workflows under `.github/workflows/`
are the list of everything else CI runs. This file is the remainder: which
tests need a daemon and why they are never skipped, the Python version, how to
run a gate on its own, what the coverage figure is measured over, and how a
mutation run and the review helpers' time budget, which no workflow makes,
are made by hand.

**Where §12 and this file disagree, §12 wins**, and the disagreement is a bug
report against one of them. This file is outside the blueprint tree, so
`/check-links` does not reach it; `/validate-blueprint` does, because it is
named in that command's scope.

## Where the suites are

`dotnet test Platform.slnx` runs every test project the solution names, and
`Platform.slnx` is the only list of them. Everything else is stdlib Python or
shell, kept beside the thing it checks, and **the workflow that runs it is
the enumeration** — `ci.yml` tests each gate and then runs it, and each
workflow beside it is the run of whatever it watches, with a suite beside it
where the gate has one. None
of those suites is in `Platform.slnx`, so a green solution says nothing about
any of them; read the workflows, not this file, for what exists.

To run one locally, do what its workflow step does, from the directory the
step runs in, with `py -3.14` in place of `python`. A suite is the command
its test step spells. The gate is the command its enforcing step runs, except
where *Running a gate on its own* below gives another, or `gates.yml` runs
the base commit's copy, where a local run is of the checkout's own. Several
trees under `deploy/` carry a README stating what their gate asserts and,
more usefully, what it does not — the chart gate reaches no cluster, the
observability gate no Prometheus, the realm gate a file locally and a live
realm only from a workflow holding a credential, and nothing in the canary
tree has established that a replica ratio is a traffic ratio.

The review helpers' suite under `.claude/scripts/` is the one with
requirements a workflow step does not show: `bash`, `grep`, `git` and `jq`
on `PATH`, and no network. The `gh` its ledger cases call is a stub the
suite writes itself, so no `gh` is needed. Each module is named for its
subject — one helper, a family of helpers, or the harness's deny list — and
its test classes name the properties they check.

**Each of its modules has a time budget, on Windows.** CI runs the whole
suite only on Linux and times no module anywhere, so nothing there notices a
module that has become slow on the platform this repository's sessions run
it on. `py -3.14 tools/suite-budget/suite_budget.py` runs each module in a
process tree of its own, as `discover -s .claude/scripts -p <module>`, and
names every one that fails, passes past its ceiling, or is still running at
`KILL_FACTOR` times it — stopped there with every process still in its tree,
so a hang reads as a hang. It is a measurement a session runs, not a gate: its
ceilings are Windows figures, which a shared Linux runner would judge
against nothing, so `ci.yml` runs its suite alone. Run it after a change
that adds a module there or slows one. The ceilings are `CEILINGS` and
`DEFAULT_CEILING` in that script, and each named ceiling follows its row in
this table. The table's base measurement ran each module alone on Windows 11
under Python 3.12 at `c199b7dd`: 704 tests, 482 seconds in all. The script's
suite holds each named ceiling to its row, and a module with no row to
`DEFAULT_CEILING` alone: a `chore/harness-sync-*` branch is never committed
to (`docs/superpowers/plans/2026-11-05-shared-harness-4-dispatch-syncs.md`,
*Global Constraints*), so a module a sync adds arrives before its row, and a
suite that refused it would turn every such sync red until a person landed
one. The script's report marks that module `unmeasured`, and a slow one
still fails there on the default ceiling. A row, and the named ceiling it is
due, may land before its module too. The cost is that a module stays
unmeasured until a session runs the script and lands its row, which only
that report flags, and that a row outlives a module a sync deletes, which
nothing flags.

| Module | Seconds | Module | Seconds |
|---|---:|---|---:|
| `test_git_rebase_onto_main.py` | 196.4 | `test_index_query_hint.py` | 4.7 |
| `test_git_argv_guard.py` | 57.3 | `test_gh_label_ensure.py` | 4.1 |
| `test_git_pr_trailer_helpers.py` | 37.3 | `test_index_argv_guard.py` | 3.3 |
| `test_git_worktree_remove.py` | 33.6 | `test_hint_bound.py` | 3.1 |
| `test_pr_helpers.py` | 47.1 | `test_edit_target_guard.py` | 2.9 |
| `test_sweep_slices.py` | 16.3 | `test_gh_issue_suppresses.py` | 2.1 |
| `test_index_search_hint.py` | 16.9 | `test_pr_for_branch.py` | 1.3 |
| `test_git_worktree_fork.py` | 13.3 | `test_team_board.py` | 0.9 |
| `test_mutation_survivors.py` | 13.0 | `test_refresh_index.py` | 0.8 |
| `test_cbx.py` | 10.8 | `test_harness_denies.py` | 0.7 |
| `test_ship_landing_method.py` | 9.9 | `test_root_ignore_covers_nested.py` | 0.4 |
| `test_git_worktree_detach.py` | 7.4 | `test_system_sleep.py` | 0.3 |
| `test_index_mcp_root.py` | 6.6 | `test_command_grants.py` | 0.2 |
| `test_gh_issue_create.py` | 5.3 | `test_command_runbooks.py` | 0.2 |
| `test_issue_decisions.py` | 4.2 | `test_hook_timeouts.py` | 0.2 |
| `test_dispatch_run.py` | 4.1 | `test_watch_session.py` | 0.3 |
| `test_dispatch_board.py` | 1.5 | `test_ship_dispatched.py` | 0.1 |
| `test_python_hygiene.py` | 0.9 | `test_git_branch_drop.py` | 36.6 |
| `test_pr_helpers_backend.py` | 47.3 | `test_git_push_force.py` | 20.9 |
| `test_git_trailer_pr.py` | 5.7 | `test_sed_crlf_guard.py` | 3.7 |
| `test_destructive_classes.py` | 1.3 | `test_harness_denies_backend.py` | 0.5 |
| `test_command_grants_backend.py` | 0.3 | `test_command_runbooks_backend.py` | 0.1 |
| `test_dispatch_run_backend.py` | 0.1 | `test_gh_issue_suppresses_backend.py` | 0.1 |
| `test_sync_pr.py` | 93.1 | `test_git_worktree_sync.py` | 12.8 |
| `test_dispatch_sync.py` | 6.9 | `test_gh_issue_harness.py` | 6.6 |
| `test_ship_sync.py` | 0.1 | | |

`test_team_board.py` arrived after that measurement and was timed the same
way on its own branch, #1578's; so were the five `/dispatch` modules, on
#1691's, each run alone by this script. `test_python_hygiene.py` arrived with
the sync to blueprint-harness 9b14fbb and was timed alone on its branch, as
`discover -s .claude/scripts -p test_python_hygiene.py` over three runs. The
eleven modules the sync to blueprint-harness 7ad38e1 added, and
`test_pr_helpers.py` and `test_sweep_slices.py`, which it cut, were timed by
this script on that sync's branch. `test_sync_pr.py` arrived with the sync to
blueprint-harness f2bf6db and was timed alone as
`discover -s .claude/scripts -p test_sync_pr.py`, because this script stops a
module with no ceiling of its own at `KILL_FACTOR` times `DEFAULT_CEILING`. The
four modules the sync to blueprint-harness e9bfa06 added were timed by this
script on that sync's branch, and their rows landed before it.
`test_git_trailer_pr.py` was timed by this script on a copy of the head of
the sync to blueprint-harness 471c189, which adds it, the middle of three
runs; its row landed before it.

**Why Python is `py -3.14`** (`.harness/agent-rules.md`, *Hard rules*,
owns the rule). `.harness/python-version` names the version, every
`setup-python` step in CI pins it, and
[the Python version gate](../.github/python-version-gate/README.md) reads both.
A suite run under another version judges code the runner does not execute: a
newer interpreter accepts APIs the pinned one lacks. The scaffold *script* is a
different matter: running it tests no version, so plain `python` is fine there.

## Docker is not optional

A test project needs a daemon when a class in it joins a collection carrying
`Category=Integration`, and the projects that do are the directories this
finds a file in:

```bash
rg -l '^\[Trait\("Category", "Integration"\)\]' tests/
```

The anchor matters: unanchored, the pattern also matches the doc comments
that mention the attribute.

Each such collection starts its own container set
([§12.4](backend-architecture/12-test-strategy.md)'s stated price). Without a
daemon they fail on `Failed to connect to Docker endpoint`, which is a true
statement about the machine rather than a defect in the branch.

`dotnet test Platform.slnx` runs all of those projects at once against one local
daemon, where CI shards them so that no runner's daemon carries them all, and a
daemon that busy can refuse a container start or an image build that a moment
later succeeds. Every fixture therefore makes those calls through `DaemonRetry`
in `Common.TestSupport`, which tries a refused one again a bounded number of
times and then lets the last refusal through, so a machine with no daemon still
fails rather than skips.

A retry cannot reach one failure: Testcontainers' `ResourceReaper` initialiser
parses an image tag under a one-second regex timeout, and a type initialiser
that threw never runs again in the process, so every fixture after it fails
alike. `TestcontainersWarmUp` in `Common.TestSupport` runs that initialiser
and `TestcontainersSettings`' before the first builder and names their
failure, and only a new process recovers. Every fixture that builds a
container calls it there, through
`TestcontainersWarmUp.Build` where that builder is a field initialiser, and a
new fixture does the same. CI's integration shards take the new process: a
shard whose first attempt fails with that named failure runs once more, with
the first attempt's results removed, and the run is posted on
[#960](https://github.com/alexander-shamray/blueprint-backend/issues/960) for
the recurrence count. A first attempt without it is final. The retry runs the
whole shard, so a failure beside the named one gets a second run too.

**They are not skipped when the daemon is absent, and that is a decision.** A
skip on a missing daemon **fails open**: CI goes green on a runner whose Docker
broke, and nobody finds out until the thing those tests were guarding breaks in
production. [ADR-010](backend-architecture/adr/ADR-010-testcontainers-not-in-memory-providers.md)
already made real infrastructure non-optional, and this is the same rule one
layer down.

**A category is the opposite of a skip, which is why one exists and the other
does not.** Selecting a test *out* by category runs a smaller suite and says
so; skipping it runs the suite and reports a pass. The next section is about
the first.

**A conformance suite needs no daemon and reads its target from the
environment.** `tests/Payments.Conformance.Tests`,
`tests/Shipping.Conformance.Tests` and `tests/Notifications.Conformance.Tests`
each start their simulator in process when given no address, so `dotnet test`
runs them in the stage with no daemon; a `CONFORMANCE_BASE_ADDRESS` left set
in a shell points all three at whatever that names instead. Their READMEs
([payment](../tests/Payments.Conformance.Tests/README.md),
[carrier](../tests/Shipping.Conformance.Tests/README.md),
[SMS](../tests/Notifications.Conformance.Tests/README.md)) own the variables,
and the image built from each is run by hand there, not by a test.

**`tests/Keycloak.PhoneSignIn.Tests` builds the image it tests, and its first
run reaches Maven Central.** It builds
[ADR-303](backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)'s
Keycloak image from `deploy/keycloak/phone-sign-in/` through the daemon, so
the machine needs no JDK and no Maven, but the build stage downloads Maven's
plugins and Keycloak's modules the first time, which takes minutes. A machine
with no route there fails the suite rather than skipping it. CI's integration
stage builds the image from the layer cache first and names it in
`PHONE_SIGN_IN_IMAGE`, and the fixture runs an image of exactly its own name
instead of building one.

## A hung run ends by itself

**Every test project ends its own hang, locally as in CI.**
`Directory.Build.props` passes the hang-dump extension and `TestHangLimit` to
each one, so a run in which no test has ended for that long is dumped and
killed, and fails. The dump goes to the results directory, `TestResults/` where
the command ran unless it names one, beside a `_hang.log` naming the tests still
running. It is a full dump of the process, so delete it once read. A breakpoint
held past the limit is a hang to the extension, and `-p:TestHangLimit=2h` gives
that run longer. `--hangdump-timeout` on the command line is refused, since the
project already passes one.

**A local run of the whole solution can end on `Handle is not initialized`
before any test**, a race inside MSBuild in the launcher: run it again. Do not
set `MSBUILDNOINPROCNODE` against it: a run can then end on
`ComputeRunArguments` instead, and one that goes on has lost every project's
hang limit and coverage filter without a word. CI's stages are not exposed, as
they start each project by the script `Directory.Build.props`' `WriteTestHost`
writes on Linux.

**The limit counts a container image's pull, so CI makes the pulls first.** A
suite that waits on a slow registry ends no test, and is ended as a hang that
names none. Each integration shard, the scaffold's job for the composite
host, `removal-build` and `rename-build` therefore pulls what its suites start in a step before
them, each pull ended and tried again if it stalls, so a registry that stays slow fails that
step and names the image. `pulls` in `ci.yml`'s `integration` matrix holds a
shard's names, and a step after the suites fails the job if one of them pulled
an image left out, so a fixture that starts a new image adds it there, and to the
pull of every other job that runs its suite, as `removal-build` runs the
`Platform.*` ones and `rename-build` runs `Web.Bff.Tests`.
Testcontainers' own reaper image is the exception.
Locally, the first run after an image moves still pulls inside the limit, and
`docker pull` beforehand avoids it.

**A test starts and stops a bus through `BoundedBus`** in `Common.TestSupport`,
never by the bus's own calls. A broker that refuses a declare leaves a start
waiting for ever, and a cancelled token may not end it, because the bus then
stops with no limit of its own. Through the helper a start that never ends fails
its test, and a stop that never ends is abandoned with a warning on it, both
well before the run's limit. A scan of `tests/` in `Common.Infrastructure.Tests`
refuses a raw call, an in-memory bus's too, since it reads the type's name and
not the transport.

## A test listens on loopback

**A test process that accepts connections beyond loopback fails its run.** On
Windows such a listener stops the run at the firewall's prompt, which nobody
answers in an unattended one. `Directory.Build.props` links
`tests/LoopbackGuard.cs` into every test project `dotnet test` runs, and on any
system it reports the address as a *Test Assembly Cleanup Failure*, since the
runtime does not say which test listened. It sees an accept and not a listen,
so a listener that never accepts goes unseen. Its own cases that listen on
every interface skip on Windows, where they would raise the prompt, and run on
CI's Linux.

Bind to `127.0.0.1`. An address nobody chose usually comes from a
`Kestrel:Endpoints` entry in configuration, which outranks `--urls`; a
referenced host's own `appsettings.json` is kept out of the root of the test's
output, where a server the test starts would read it.

**A test process that asks the system's resolver for another machine by a bare
name fails its run too**, through `tests/ResolverGuard.cs`, linked and reported
the same way. A bare name has no dot and is neither `localhost` nor the
machine's own; Windows asks the whole network for one. A name under `.invalid`
passes. It sees the runtime's own lookups only, so one a native client makes,
as SqlClient's on Windows, goes unseen.

## Categories

Every test that needs a container carries `Category=Integration`. Everything
else carries no category at all, so the two filters partition the suite:

```bash
dotnet test Platform.slnx --filter "Category!=Integration"   # no daemon needed
dotnet test Platform.slnx --filter "Category=Integration" --ignore-exit-code 8   # the container half
```

**The trait is declared on the collection definition, not on each test class,
and that is the whole design.** xUnit v3 applies a collection's traits to every
test in it, so *joining the container collection is carrying the category*.
There is no per-class attribute for a new test class to forget, and no
reflection gate needed to check that nobody did — the thing that decides the
category is the same thing that decides whether the test gets a container.

```csharp
[CollectionDefinition(nameof(IntegrationCollection))]
[Trait("Category", "Integration")]
public sealed class IntegrationCollection : ICollectionFixture<ServiceFixture>;
```

**No container starts in the fast half**, and the mechanism is the reason
rather than an observation: xUnit constructs a collection fixture only when a
test in that collection runs, so filtering the collection out means the
container is never asked for. Pointing `DOCKER_HOST` at a dead endpoint does
not prove this — Testcontainers can ignore the variable and pass against the
real daemon — so a claim that a run started nothing is checked with
`docker events --filter event=create` over the window, never inferred from a
green exit under an override.

The category goes on a **collection** rather than a project because the two
can differ: `Web.Bff.Tests` is one project in which some tests need no
container, some need an identity provider, and those over ADR-051's
projection need SQL Server and the broker through `BffIntegrationCollection`,
so a project-level split would have had nothing to split. What the category
buys there is a container start rather than a fast suite, because §9.7's
resilience tests wait on real timeouts either way.

**A test class that needs a container and forgets the collection fails loudly
rather than quietly**, which is the direction this has to fail in. It has no
fixture, so it does not run against one; it also carries no category, so it
runs in the fast half and fails there. What it cannot do is report a pass.

## Running a gate on its own

Run by hand, a gate with a suite is tested and then run
(`.harness/agent-rules.md`, *Hard rules*), so a green suite says the gate works
and not that this checkout passes it; a gate without one is only run. A
workflow can run the two the other way round, as `gates.yml` does for
[the locality gate's README](../.github/locality-gate/README.md)'s reason.
Most gate runs are the workflow step verbatim. The entries below are the ones
a step does not show whole, and the gates whose invocation
[`docs/change-locality.md`](change-locality.md) §3's Class D places here,
each pointing at the README that owns its claim.

**The stage gate needs three `dotnet test` runs first**, which are
[§15.1](backend-architecture/15-cicd-deployment.md)'s unit and integration
stages with the architecture gates split off in front, for the
instrumentation reason under *Coverage* below. CI runs the integration stage
as shards, each a job with its own build whose test hosts it starts, and
hands every stage's results to one last job, which runs this gate and the
coverage report over them; `ci.yml`'s `integration` job argues why the
shards' filters partition the stage. Run here, the stage is one invocation:

```bash
rm -rf ./TestResults
dotnet test Platform.slnx --filter "FullyQualifiedName~ArchitectureTests" \
    --ignore-exit-code 8 --report-trx --results-directory ./TestResults/architecture
dotnet test Platform.slnx --filter 'FullyQualifiedName!~ArchitectureTests&Category!=Integration' \
    --ignore-exit-code 8 --report-trx --results-directory ./TestResults/unit
dotnet test Platform.slnx --filter "Category=Integration" \
    --ignore-exit-code 8 --report-trx --results-directory ./TestResults/integration

py -3.14 .github/pipeline-gate/pipeline_gate.py stages \
    ./TestResults/architecture ./TestResults/unit ./TestResults/integration
```

**The TRX report and the directories are not decoration.** The gate counts from
TRX and looks for those three directory names, so a bare `dotnet test` runs
the stages and leaves it nothing to read. What it asserts over them is
[its README](../.github/pipeline-gate/README.md)'s. **Nor is the `rm`**: the
gate and the coverage reporter read every file under those directories, and a
run that writes no results leaves an earlier run's to be counted, where CI
starts clean. The single quotes keep an interactive shell's history expansion
off the filter's `!~`.

**The domain-name gate needs nothing in front of it**, and its suite reads
this checkout's chapters as well as a fixture tree:

```bash
py -3.14 -m unittest discover -s .github/domain-name-gate
py -3.14 .github/domain-name-gate/domain_name_gate.py check
```

What it refuses is [its README](../.github/domain-name-gate/README.md)'s.

**The output gate needs a build in front of it**, and its step does not say
so because the build is the line above it in the same job. Run on its own it
reads a tree, so what it reports is about whichever build ran last — or, on a
fresh clone, about none:

```bash
dotnet restore Platform.slnx
dotnet build Platform.slnx
py -3.14 .github/output-gate/output_gate.py
```

`--no-restore` on the build is fine once a restore has happened. What the
gate asserts, and why it needs both, is
[its README](../.github/output-gate/README.md)'s.

**The declared-reference gate needs a restore in front of it**, and its suite
needs nothing:

```bash
py -3.14 -m unittest discover -s .github/declared-reference-gate
dotnet restore Platform.slnx
py -3.14 .github/declared-reference-gate/declared_reference_gate.py
```

What it refuses is [its README](../.github/declared-reference-gate/README.md)'s.

**The licence gate's published half needs a restore in front of it**, and the
rest of the gate needs nothing:

```bash
dotnet restore Platform.slnx
py -3.14 .github/licence-gate/licence_gate.py --published
```

What it reads is [its README](../.github/licence-gate/README.md)'s.

**The closure gate and the locality gate need a pull request**, so their live
runs take a number, `pr` below, and a `gh` session that CI has and a checkout
does not:

```bash
pr=1700
gh pr view "$pr" --json number,url,body,commits,closingIssuesReferences,headRefOid,author |
    py -3.14 .github/closure-gate/closure_gate.py

gh api "repos/{owner}/{repo}/pulls/$pr/files" --paginate --jq '.[] | {filename, previous_filename, status}' |
    jq -s --argjson pr "$(gh pr view "$pr" --json number,body,changedFiles)" '$pr + {files: .}' |
    py -3.14 .github/locality-gate/locality_gate.py
```

The second reads the paginated files endpoint rather than
`gh pr view --json files`, which is one page; why it needs `changedFiles`,
`previous_filename` and `status` beside it is
[its README](../.github/locality-gate/README.md)'s. It judges ignored paths
against the checkout it runs in, so run it on the pull request's branch. What
the first compares is [its README](../.github/closure-gate/README.md)'s.

**The first run skips the red-main cause check**, so it can pass a pull request
CI refuses: it hands the gate no issue title, and what hangs on one is
[*A red main's cause*](../.github/closure-gate/README.md#a-red-mains-cause).
The live run of that check is the closure step of
[`gates.yml`](../.github/workflows/gates.yml).

**The commit gate needs a pull request's number and a base**, and reads git
rather than `gh`, so a branch can run it once its pull request exists, `pr`
again its number:

```bash
pr=1700
git fetch origin main
py -3.14 .github/commit-gate/commit_gate.py --pr "$pr" origin/main HEAD
```

What it reads and judges is [its README](../.github/commit-gate/README.md)'s.

**The comment gate needs only a base**, because it diffs the checkout's own
history, so a branch can run it before it has a pull request:

```bash
git fetch origin main
py -3.14 .github/comment-gate/comment_gate.py --base origin/main
py -3.14 .github/comment-gate/comment_gate.py --tree src/Services/Catalog
```

The second form judges every line under the named paths rather than a diff,
which is how a sweep proves a tree is under the rule.

What it reads and judges is [its README](../.github/comment-gate/README.md)'s.

**The plan-size gate** reads a directory and needs no base:

```bash
py -3.14 .github/plan-size-gate/plan_size_gate.py
```

What it reads and claims is [its README](../.github/plan-size-gate/README.md)'s.

**The SQL style gate** reads the tracked tree and needs no base:

```bash
py -3.14 -m unittest discover -s .github/sql-style-gate
py -3.14 .github/sql-style-gate/sql_style_gate.py
```

What it reads and claims is [its README](../.github/sql-style-gate/README.md)'s.

**The list-shape gate** needs a base, or a tree to read whole, and `--fix`
rewrites what either names:

```bash
py -3.14 -m unittest discover -s .github/list-shape-gate
py -3.14 .github/list-shape-gate/list_shape_gate.py --base origin/main
py -3.14 .github/list-shape-gate/list_shape_gate.py --tree src
py -3.14 .github/list-shape-gate/list_shape_gate.py --base origin/main --fix
```

What it reads and claims is [its README](../.github/list-shape-gate/README.md)'s.

**The Python version gate** reads the tree and needs no base:

```bash
py -3.14 -m unittest discover -s .github/python-version-gate
py -3.14 .github/python-version-gate/python_version_gate.py
```

What it reads and claims is [its README](../.github/python-version-gate/README.md)'s.

**The pin-age check** reads the network, so CI runs its suite and a schedule
runs it:

```bash
py -3.14 -m unittest discover -s .github/pin-age
py -3.14 .github/pin-age/pin_age.py
```

What it reads and claims is [its README](../.github/pin-age/README.md)'s.

**The path-length gate** reads the tracked tree and needs no base:

```bash
py -3.14 -m unittest discover -s .github/path-length-gate
py -3.14 .github/path-length-gate/path_length_gate.py
```

What it reads and claims is [its README](../.github/path-length-gate/README.md)'s.

**The ADR index gate** reads the tree; on a branch behind `main`, `--base`
reads `main`'s ADR names too, and `--write` puts the rows back in order:

```bash
py -3.14 -m unittest discover -s .github/adr-index-gate
py -3.14 .github/adr-index-gate/adr_index_gate.py --base origin/main
py -3.14 .github/adr-index-gate/adr_index_gate.py --write
```

What it reads and claims is [its README](../.github/adr-index-gate/README.md)'s.

**The release gate** compares two revisions, so `check` names the one that
runs, here `main` where the branch left it, and `history` says what it would
have answered to past pushes:

```bash
py -3.14 -m unittest discover -s .github/release-gate
py -3.14 .github/release-gate/release_gate.py check --base "$(git merge-base origin/main HEAD)"
py -3.14 .github/release-gate/release_gate.py history --since <revision> --jobs 3
py -3.14 .github/release-gate/release_gate.py rollout --workload ordering-api --head HEAD \
    --served ordering-api=<revision>
```

Its other half runs both versions on a Compose stack, so it needs a daemon, a branch rebased onto `origin/main`, whose
images it pulls, the change's images built first, and a teardown after:

```bash
docker compose -f deploy/compose/docker-compose.yml build
py -3.14 .github/release-gate/two_versions.py --base origin/main \
    --old "ghcr.io/alexander-shamray/blueprint-backend/{}:main"
docker compose -f deploy/compose/docker-compose.yml down -v
```

What each reads and claims is [its README](../.github/release-gate/README.md)'s.
The first half reads the OpenAPI document of each host that serves one from the record beside that host's suite,
`tests/<Host>.Tests/openapi.json`. A change to the document fails `The_served_document_is_the_recorded_one`, whose
message names the file to replace and the live one to replace it from.

**The duplication gate needs Node and the jscpd it pins**, installed outside
the checkout before it measures. Its suite needs neither:

```bash
py -3.14 -m unittest discover -s .github/duplication-gate
```

The lines that install, measure, check and record, and what the gate claims,
are [its README](../.github/duplication-gate/README.md)'s. Its baseline holds
the contracts and the mappers that fill them in a slice of their own, measured
and unbounded:
[§9.1](backend-architecture/09-messaging.md#91-integration-events) has each
contract own its types, so a member every order event gains is repeated by rule.

**The issue-form gate needs the repository's labels**, which a `gh` session
reads and pipes in:

```bash
py -3.14 -m unittest discover -s .github/issue-form-gate
gh label list --limit 1000 --json name | py -3.14 .github/issue-form-gate/issue_form_gate.py
```

What it reads and claims is [its README](../.github/issue-form-gate/README.md)'s.

**The Compose smoke needs a running daemon, and its run changes the machine it
runs on**, so its teardown is part of what it asserts rather than tidying: RabbitMQ seeds its default user only on an
empty database, and a plain `down` keeps the broker's database (§14.1), so
only after a `down -v` does the next run prove ADR-036's absence of `guest`
from nothing.

```bash
docker compose -f deploy/compose/docker-compose.yml config -q
docker compose -f deploy/compose/docker-compose.yml up -d --wait --quiet-pull
docker compose -f deploy/compose/docker-compose.yml down -v
```

`config -q` runs first so that a YAML error costs no image download to find,
and `up --wait` is the assertion rather than the setup — it exits non-zero if
a healthcheck never passes, and a one-shot that another service gates on with
`service_completed_successfully` satisfies it by exiting 0, so the migrators'
exit codes are part of what this proves. `rabbitmq` is built rather than
pulled, so an image build rides on the `up`. The workflow then holds the
local Grafana's loaded rules and dashboards to `deploy/observability/`;
`deploy/compose/README.md`'s *What the local Grafana loads* gives the reads
to run it locally.

**The game day causes each alert on that stack and runs its runbook's first
step.** Its suite and its coverage test (every runbook has a script or a
stated reason) need no daemon; the run itself does, with the stack up:

```bash
(cd tools/game-day && py -3.14 -m unittest)
py -3.14 tools/game-day/game_day.py outbox-broker
```

A run takes minutes per runbook, because each waits out a rule's threshold
and its intervals, and over half an hour where the rule reads a 30-minute
window, so CI runs the suite on pull requests and the run itself only by
`workflow_dispatch`, one job and one stack per runbook and never on a
schedule. [Its README](../tools/game-day/README.md) owns what a pass proves,
and its *Running it in CI* why the run is not scheduled.

**The cluster runs start a throwaway Kubernetes cluster each.** One installs a
service, asks it for something and rolls it by `deploy.yml`'s own steps; the
other installs every release, walks an order, tries the network policies and
restores the databases. Their suite needs `bash` and no daemon; the runs need
one, and `helm` and `kubectl` on `PATH`:

```bash
(cd tools/cluster && py -3.14 -m unittest)
py -3.14 tools/cluster/cluster.py run
py -3.14 tools/cluster/releases.py
```

[Their README](../tools/cluster/README.md) owns what a pass proves, and its
*In CI* when CI runs them.

**`HELM=` is an override, not a gate run.** The chart gate runs
`helm dependency update` itself — `file://` dependencies resolve from disk, so
there is no network step and no chart repository — and this only tells it
where the executable is when `helm` is not on `PATH`. `PYTHON=` does the same
for the interpreter that reads its cases out of the deployables' descriptors,
and on Windows it is `py -3.14`, because `python3` there is the Store's stub:

```bash
HELM=/path/to/helm PYTHON="py -3.14" bash deploy/helm/smoke.sh
```

## Coverage

**Reported, not gated** —
[the reporter's README](../.github/coverage/README.md) says why, and what it
reads. What this section carries is the invocation and what the figure is
measured over.

```bash
rm -rf ./TestResults
dotnet test Platform.slnx --filter 'FullyQualifiedName!~ArchitectureTests&Category!=Integration' \
    --ignore-exit-code 8 --coverlet --coverlet-output-format cobertura \
    --results-directory ./TestResults/unit
dotnet test Platform.slnx --filter "Category=Integration" \
    --ignore-exit-code 8 --coverlet --coverlet-output-format cobertura \
    --results-directory ./TestResults/integration
py -3.14 .github/coverage/domain_coverage.py ./TestResults/unit ./TestResults/integration
```

**`--results-directory` is not decoration either.** Without it the collector
writes both stages' reports to `TestResults/` where the command ran, and the
reporter, handed the two stage directories, finds nothing and exits non-zero.

`Directory.Build.props` filters the report to `[*.Domain]*`, the Domain
assemblies, and the run asks for Cobertura. That is §12.9's "watch coverage
of the domain layer specifically — that is where it should be near-total,
and where it is cheapest to achieve", made into an artefact instead of an
instruction. Three things about that filter are deliberate:

- **It is a pattern, not a list.** Every service's Domain matches it the day
  it exists. A list would have to be edited by whoever adds a service, which
  is exactly the edit that gets missed.
- **It measures the domain assemblies over the *whole* run**, not the domain
  test projects. Domain types are exercised by application and API tests too,
  and a figure taken from `*.Domain.Tests` alone would under-report the thing
  it is named after.
- **The collector is `coverlet.MTP`**, a runner extension
  `Directory.Build.props` puts in every test project, so one option set
  serves the whole solution
  ([ADR-254](backend-architecture/adr/ADR-254-tests-run-on-microsofttestingplatform-v2-superseding-the-vstest-adapter-passage-of-121-2389.md));
  its licence is registered in
  [Appendix B](backend-architecture/appendix-b-licences.md).

> **The architecture gates run first and uninstrumented, and that seam is
> instrumentation rather than preference.** §4.2's gates read
> `GetReferencedAssemblies` on the Domain assemblies; the coverage filter
> instruments exactly those and nothing else, rewriting them on disk for the
> run; and on the Linux runner a Domain assembly Microsoft's collector
> instrumented, before ADR-254, reported a `netstandard` reference its source
> cannot have. It did not reproduce on Windows, where the same collector
> left the assembly byte-identical, so a green local suite says nothing
> about this and the runner is the only thing that can. Adding `netstandard`
> to the Domain allow-list was the one-line alternative and is the wrong one:
> it relaxes an architecture rule everywhere, for ever, and in every service
> the scaffold renders, to accommodate a test tool.

## Mutation

**Reported, not gated, and run by a person rather than by CI.** The figure
above says what the domain tests execute; a mutation run says what they
detect. `/mutation-sweep` runs every domain project at the committed `HEAD`
and files what survives, and
[its argument](commands/mutation-sweep.md) says why the runner and the
mutators are fixed as they are. One project by hand, with the same
configuration, from its test project's directory:

```bash
dotnet tool restore
cd tests/Ordering.Domain.Tests
dotnet restore
dotnet tool run dotnet-stryker --config-file ../../.claude/scripts/stryker-config.json \
    --target-framework "$(dotnet msbuild -getProperty:TargetFramework | tr -d '\r')" \
    --output ../../artifacts/mutation/Ordering.Domain
```

The report lands under `artifacts/`, which is git-ignored, as
`reports/mutation-report.json`. Its build and its test runs are the
project's own, and the configuration sets `break-on-initial-test-failure`,
so a failing build or a failing test stops it before any mutant runs.

**The project is restored, and its target framework named, before Stryker
runs.** Its analysis reads the framework from the project file alone, and
`Directory.Build.props` sets it here; left unnamed, a Windows host with
Visual Studio installed analyses with that MSBuild, which cannot resolve the
.NET SDK, and Stryker stops before it mutates anything. Its fallback
restore does not resolve an unrestored project on Windows either. The flag
takes what the project evaluates to, so the props file stays the
framework's one owner, and `mutation-run.sh` restores and names it the same
way for each project.

## What an assertion must hold

**A test that cannot fail is the costliest defect here**: it reads as
coverage while the behaviour behind it goes unverified, and from 2026-10-15
to 2026-10-23 about a third of the issues filed in this repository were
tests of that kind. Four rules close the shapes those issues share, and a
reviewer reads a new test against them.

- **Bound both sides.** A time, count, size or age is asserted between a
  lower and an upper bound, or exactly; never against a floor alone.
- **Wait on the test's own signal.** A test waits for the event it is about
  (the inbox's suppressed count, its own message's consumed signal, a
  `TaskCompletionSource` the handler completes), never for a fixed delay, a
  sentinel message, or the harness recording a fault before the code under
  test has unwound.
- **Assert the exact count.** `Assert.Equal(n, …)`, not a floor of `n`,
  unless the test says why more is correct.
- **Show that it fails.** A test added for a fix is run once against the
  unfixed code, and the pull request says it failed there.

## Where a test goes

[§12.1](backend-architecture/12-test-strategy.md)'s table is the answer and
every row names a project. Two things about it are easy to get wrong from
inside a checkout:

- **`*.TestSupport` is not a test project**
  ([§4.1](backend-architecture/04-solution-structure.md)). A service's exists
  so that two suites can share a fixture without referencing each other, and
  `Common.TestSupport` is the body those fixtures derive from
  ([ADR-056](backend-architecture/adr/ADR-056-a-services-fixture-derives-from-one-shared-body-under-tests.md)).
  None is run. The `[Fact]`s `Common.TestSupport` holds are in abstract
  classes, and run in the test projects that derive from them, under each
  project's own class name
  ([ADR-265](backend-architecture/adr/ADR-265-a-suite-every-service-runs-alike-is-an-abstract-class-in-commontestsupport-2465-adding-to-adr-056.md)).
- **Ordering's handler tests that need the fixture live in
  `Ordering.Api.Tests`**, not in `Ordering.Application.Tests` where §12.1's row
  would put them: `ICurrentUser` is `HttpContextCurrentUser`, and a handler
  resolved in a bare scope has no principal to bind a subject from.
  `Ordering.Application.Tests` needs no container: beside §12.5's saga suite
  it holds the handler tests that construct a handler over fakes
  ([E.7.3](backend-architecture/appendix-e-reference-domain.md#e73-where-the-handler-tests-live)).

## Architecture rules are tests

[§4.2](backend-architecture/04-solution-structure.md)'s dependency table is
enforced by an `ArchitectureTests` class in each service's test suites, a
worker's in its Worker suite where a host's is in its Api suite, and a
violation is a **build failure rather than a review comment**.
They read *emitted* assembly references, so a forbidden reference nothing uses
passes them until code crosses it; §4.2 states that reach, and the
declared-reference gate above catches the reference they miss. They need no
container, so they are in the fast half:

```bash
dotnet test Platform.slnx --filter "FullyQualifiedName~ArchitectureTests" --ignore-exit-code 8
```

If a change needs one of those gates relaxed, the gate is probably right and
the design is probably wrong.

## The scaffold's suite

`tools/new-service/` renders a new service from `src/Services/Catalog` at run
time, so **changing Catalog can break the scaffold** and its tests render this
repository. They run on stdlib Python with no SDK, which means they inspect
text and never build what they render — so a Catalog test using a helper the
scaffold removes renders into a service that does not compile with every test
green. A change touching `tests/Catalog.*` is not verified until a scaffolded
service has been built; `docs/repo-map.md` carries the commands and the
cleanup.

`tools/remove-service/` is the scaffold's inverse, and its suite is the other
half of the scaffold's table: it renders a service into a copy, removes it and
compares every file, so a shared file `new_service.py` learns to edit fails
there until `remove_service.py` reverts it. It runs without a daemon or an SDK,
so it does not say that what is left compiles: CI's `removal-build` does, for
each service [ADR-439](backend-architecture/adr/ADR-439-remove-service-cuts-the-shared-test-projects-and-ci-removes-each-service-3032-amending-adr-102.md)
covers. A file of a shared test project that names a service's types goes with
the service, so a test another service needs belongs in a file of its own.

```bash
cd tools/remove-service && py -3.14 -m unittest
```

`tools/rename-product/` gives a clone another name, and its suite works the rename out over this repository, so
**any change can break it, a document's included**: a use of an old name that no rule covers fails there. It reads text
only and runs without a daemon or an SDK, so it does not say that a renamed tree compiles: CI's `rename-build` does, and
runs the tests that start no container and the BFF's
([ADR-445](backend-architecture/adr/ADR-445-a-clone-is-renamed-by-one-command-and-a-list-says-what-keeps-the-old-name-3033.md)).

```bash
cd tools/rename-product && py -3.14 -m unittest
```
