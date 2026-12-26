# Change locality — the operating contract

How an agent works this repository so that a fix or a small feature touches
its own slice and nothing shared, so that code is the source of trust, and so
that several agents can run at once, including inside one service, without
meeting in the same file.

This file does not replace the blueprint. Where a chapter and compiled code
with green tests disagree about a **fact**, the code is right until an ADR
says otherwise. A chapter is amended when a **rule** moved, never to restate
a fact the code already owns. [`docs/change-locality-plan.md`](change-locality-plan.md)
is the sequence of PRs that makes every statement below fully true; until
those land, an agent follows this file and leaves the not-yet-cleaned files
alone.

## 1. Source of trust, in order

A lower layer cites a higher one by name. It never copies the value.

1. **Gates and tests.** Green means the claim they cover is true.
2. **Code.** Types, registrations, options, constants, SQL, Helm values. A
   value a document needs lives in one named symbol; the document names the
   symbol.
3. **ADRs** — one file each under `docs/backend-architecture/adr/`, indexed
   by `appendix-a-adrs.md`. Append-only, next free number, never rewritten.
   The only documents that change a rule.
4. **Chapters** — `docs/backend-architecture/01`–`15`. The rule and the
   reason. Not an inventory, a changelog, a count, or a copy of a constant.
5. **Git.** The commit body argues the change, the PR body is the house form,
   `git log` and `gh pr list` are the index. This is the change record.
6. **`CLAUDE.md`** and the files it points at. How to act here. Nothing that
   moves when a PR lands.

`docs/superpowers/` is a frozen pre-build record. Never edit it to match
the code that followed.

## 2. The rule

**Every fact has exactly one owner, and every other mention cites the owner.**
A document may say "`RetentionPolicy.IdempotencyWindow` has a floor and the
floor is the claim's window (ADR-038)". It may not say "seven days" unless it
is the file that defines seven days.

So a change to a fact is one edit plus a search for the **symbol**, not a
search for the value across twenty-five thousand lines. The obligation to
reconcile every restatement in the corpus is withdrawn. If you meet a stale
restatement while doing something else, leave it: removing restatements is
the plan's job, one chapter per PR, and fixing one in passing widens your
touch set for no gain.

Never write, in any document — and for this rule a code comment, an XML
doc, a docstring or a configuration comment is a document:

- a number of tests, projects, ADRs, chapters, or lines;
- a package version outside `Directory.Packages.props`, except in Appendix
  B where the version itself is the decision, as Class E says. For a chapter
  the rule is mechanical: [`.github/licence-gate/`](../.github/licence-gate/README.md)
  reads every file under `docs/backend-architecture/` for a printed pin and
  fails the build on one, Appendix B excepted;
- a timeout, retry count, port, TTL or window as a raw integer in a second
  place;
- "since PR-NN", "this used to say", or the history of how a rule was
  corrected. The ADR trail is the history;
- a copy of an argument an ADR or a chapter already makes, where one
  clause and a citation would do. [`docs/style-guide.md`](style-guide.md)'s
  *Comments* section is this rule at the code's side, and
  [`docs/churn-plan.md`](churn-plan.md) is the measurement of what the
  copies cost.

A measurement is not a restatement. A commit body, a PR body, an issue,
[`change-locality-plan.md`](change-locality-plan.md),
[`churn-plan.md`](churn-plan.md) or [`churn-plan-2.md`](churn-plan-2.md)
may state a count or a value, or quote
what the corpus said, **as of a named date or commit**, because a record
of what was true when it was taken is not a claim that it is true now,
and nothing has to keep it current. The prohibition is on a document
stating a fact in the present tense in a second place.

## 3. Change classes

Name the class and the touch set before editing. Do not grow the set "just
in case". A file the work turns out to need before `/pr` opens the pull
request is one of two things: inside the class's tree set, in which case it
is **added to the row with its reason beside it** — a test needed it — and
the widening is on the record rather than rewritten out; or outside the
class's tree set, in which case the class is wrong, so change the class, not
the set. Once the pull request is open the class is final, since
`gh-pr-body.sh` refuses a description that changes it, and the touch set
grows only as `/pr`'s *The class and the touch set* admits; a file neither
admits, a review's finding included, is answered by a narrower diff or its
fix filed. A change that genuinely needs two classes names both — `C+E`
for a rule that brings a package — and its touch set is the union.

**`A+D+E` is the one three-member class**, for a service's own work that
reaches its deployment or harness tree: its arrival from the scaffold, and a
feature that brings its Compose unit, its workflow filter or a package with
it. The scaffold's own render already spans the slice, the solution file and
the Compose and CI trees, so no split of a service's arrival keeps it to
two. No other three is admitted: a rule moved inside a service's work is
still its own PR, and the touch set of `A+D+E` names the one service's paths
and the files outside the slice it edits, never a class's whole tree.

The paths each class may reach are held once, in
[`.github/locality-gate/classes.yml`](../.github/locality-gate/classes.yml),
and CI's locality gate reads them from there and from nowhere else. The gate
judges every changed path twice — against that class's set, and against the
PR body's own `| Touch set |` row — and fails the PR on a path outside
either, named; a body without exactly one of each row is refused rather than
judged. The table states each class's rule in words. Where a cell and the
file seem to disagree about a path, the file is the owner, and a set that
moves, moves there.

| Class | Examples | May touch | Never touches |
|---|---|---|---|
| **A — local** | fix a handler, tighten a test, add a validator rule, add a command field the aggregate already has | the owning slice and its tests; **or** one building block and its tests; a migration if that service's schema moved; the runbook the alert maps to, if the change alters what an operator does for it — or the file `SHARED_RUNBOOKS` in `deploy/observability/check.py` maps it to, which is then a mutex between the alerts that share it | any other document; `CLAUDE.md`; a second service "to keep the sample in sync"; the harness |
| **B — shared mechanism** | change `IdempotencyBehavior`, outbox retention, a `Common.Web` middleware, a MassTransit registration helper | the building block and its tests; the *one* service test that proves the wiring; the scaffold if a Catalog file was added or removed; each service's migration and applied-migration test when the building block's own table moved; the one chapter paragraph that states the rule; a runbook as in A | every chapter that *mentions* the mechanism; Appendix D; both services' copies unless the scaffold template or the building block's own table is the subject; the decision log, lessons, repo map, style guide |
| **C — a rule moved** | a floor changes meaning; a host must refuse a token above a bound; a prohibition gains an exception | code and tests; one new ADR; the single chapter section the ADR amends; Class E's set beside it, as `C+E`, when the rule brings a package | every historical paragraph describing the old rule (the ADR is the correction, and chapters point at it); `docs/pr-decision-log.md`; `CLAUDE.md` |
| **D — docs or harness** | a new `/command`, a style pass, a chapter split, a runbook for an alert that already fires, a new gate, this contract | only the documents, harness, workflow, deploy or tools tree the issue names, `CLAUDE.md`, and the repository's own configuration files at the root — or, when no issue was filed, the paths the touch-set row declares. A new gate is its own `.github/<gate>/` directory with the README that owns its claim, the workflow that runs it, its entry in `repo-map.md`, its invocation in `docs/testing.md` and, when it enforces a chapter's rule, that chapter's one sentence naming it | inventories "while we are here"; code; a gate's claim restated outside its README |
| **E — dependency graph** | add a package, raise a pin, add a project | the pin (exact, no `Version=` on the reference); the project file; Appendix B — identity and licence, not the version unless the version is the decision; the SDK and tool pins; the solution file; the licence register, when the licence is one it does not yet name | the chapters that use the package |

Notes that decide the edge cases:

- Crossing two building-block projects in one PR is Class B, not A.
- The gateway, the BFF and ADR-226's composite host are hosts, not
  services, and the table's rows name none of them. A change inside one of
  them is Class A for its own tree,
  and `classes.yml` says so; leaving them out would give a gateway fix no
  class at all.
- Catalog is the scaffold's template and the script reads it at run time, so
  a Catalog change that adds or removes a file reconciles `tools/new-service`
  in the same PR. That is the one extra shared surface Class A and B get.
  The scaffold's own suite reads the rendered text and never compiles it,
  so a change touching `tests/Catalog.*` is not verified until a scaffolded
  service has been built — the dogfood in
  [`repo-map.md`](repo-map.md), which CI's `scaffold-build` job repeats.
- An unused project reference is a claim about the dependency graph that
  nothing makes true. Draw one only for the member that cannot be written
  without it, and a reference existing is not permission to reach across
  §4.2 through it; [`repo-map.md`](repo-map.md) argues each edge that
  exists.
- A migration is Class A only for the service whose schema moved. Two
  migrations in one PR against two services is two PRs — except when a
  building block's own table moved, which is Class B: the shared code reads
  the column in every service from its first deploy, so each service's
  migration lands with it, and a split would leave `main` red between them.
- Appendix B is the one shared Markdown Class E must edit, because the
  licence gate makes it load-bearing. Do not also list the package in a
  chapter.
- A `.TestSupport` project is not a test project; it belongs to the service
  that owns it and is in that service's slice, except `Common.TestSupport`,
  which belongs to no service and is in no slice.

## 4. Parallel work

### Partitions

One worktree and one branch per agent, via `/branch`. Safe to run at once:

| Agent owns | Notes |
|---|---|
| `src/Services/Catalog/**`, `tests/Catalog.*` | plus `tools/new-service` when a file is added or removed |
| `src/Services/Ordering/**`, `tests/Ordering.*` | |
| one project under `src/BuildingBlocks/` and its tests | never two agents on `Common.Infrastructure` at once |
| one of `deploy/**`, `.github/**`, or one chapter under `docs/backend-architecture/` | one chapter per agent |
| `.claude/**` | one agent only: `ship.md` is one file, and a `settings.json` change applies on Claude Code's schedule (`docs/harness-boundaries.md`, *Settings self-lock and permission root*) |

### Two agents inside one service

Safe when neither needs the same per-service mutex. The mutexes are:

- `Program.cs` — the composition root;
- the `DbContext` and its model snapshot — **one migration-adding agent per
  service at a time**;
- the service's `.csproj` files;
- `tests/<Svc>.TestSupport/ServiceFixture.cs`.

Handlers, queries, validators and their tests are scanned in through
`PluggableInterfaces`, so a new slice needs none of those four. Say in the
issue — or in the touch-set row, when there is no issue — which mutex a task
needs. Do not start a second agent on the same one.

### Repo-wide mutex surfaces

Edited by one agent at a time, and named in the issue — or in the touch-set
row, when there is no issue — when a task needs one:

```
Directory.Packages.props        Directory.Build.props        Platform.slnx
.editorconfig                   deploy/compose/docker-compose.yml
deploy/compose/infrastructure.yml
deploy/compose/docker-compose.infra-only.yml
deploy/compose/keycloak/realm-export.json
docs/backend-architecture/appendix-b-licences.md
tests/Common.TestSupport/ServiceFixture.cs
```

The Compose index is on that list for one line — the `include:` entry a new
service appends — and `deploy/compose/services/*.yml` is deliberately not on
it at all: a unit file belongs to the service it deploys, so two agents adding
or changing two services never meet in one. That is what the split bought, and
naming the files it did not free is the honest half of saying so.

`.github/secret-scan/allowed/` came off the list the same way and is not a
file: it is one `.txt` per tree, each declaring the prefix it may suppress, so
an entry goes to the file covering its path and two agents suppressing findings
in two trees never edit one. The README beside them argues why every one of
them is still under the gate rather than beside the code it accepts.

`docs/backend-architecture/appendix-a-adrs.md` was never on the list and is
kept off it differently: every new ADR appends a row to its one table, so
`.gitattributes` merges the file by union and a git merge or rebase keeps two
appended rows without a conflict. What that does to the table's rows is
refused by the gate its [README](../.github/adr-index-gate/README.md)
describes, which also says what neither covers.

## 5. The procedure

What an agent does instead of touring the corpus:

1. Read the issue. Name the class and the touch set before the first edit
   — in the issue, or in the first commit's body when there is none — and
   copy them into the PR body's `| Class |` and `| Touch set |` rows when
   `/pr` opens it, with any file added before then and its reason (§3). CI's
   locality gate reads the pair on every push and every edit to the body,
   so a row that is missing or a path outside either set is a red check
   and not only a review finding.
2. Search **code** for the symbol: `rg` over `src/` and `tests/`.
3. Open the owning chapter section only for Class B or C, and only the
   paragraph that states the rule. Open an ADR only to cite it or, in Class
   C, to append the next one with `/new-adr`.
4. Write the test first (§12), then the change.
5. Run the smallest suite that can fail for this class.
   `docs/testing.md` has the invocations; `dotnet test Platform.slnx
   --filter "Category!=Integration"` needs no daemon.
6. After a Catalog change, run the scaffold's unit tests with `py -3.12` —
   a file added or removed is what forces `tools/new-service` to change —
   and after a change touching `tests/Catalog.*`, the four-command dogfood
   in `docs/repo-map.md` as well.
7. `/validate-blueprint` after Class C, or after an edit to a file in its
   scope — a chapter or appendix, `docs/roadmap.md`, `docs/testing.md`. Not
   after Class A. `/ship` selects its checks by the same class.
8. Commit with `/commit`; the body argues the change and, when the change
   closes an issue, carries a bare `Closes #n` line. Open the PR with `/pr`.
9. In the review loops, a finding that asks for a restated count, a
   "since PR-NN" sentence, or a corpus-wide rename of something whose owner
   site is already correct is answered by citing this file, not by editing.
   A finding against a comment is closed by shortening or deleting the
   comment, never by appending the correction to it.
10. Stop. Do not open `CLAUDE.md` looking for a sentence that still names the
    old type.

## 6. What still applies

Locality waives one rule: that every mention of a fact must be rewritten in
the same PR. It waives nothing else. In particular:

- tests ship in the same PR as the code they cover (§12);
- exact pins in `Directory.Packages.props`, never `Version=` on a reference;
- the dialect in [`docs/style-guide.md`](style-guide.md): British prose,
  identifiers keep their real spelling, 80-column prose, 120-column code;
- the guide's *Comments* section: a comment says why and cites the owner,
  in code exactly as a chapter would;
- ADRs appended, never rewritten;
- `main` stays green;
- when a change closes an issue, `Closes #n` as a bare line, not only
  inside a table cell;
- a kind label and a severity label on every issue;
- no `#pragma`, no real credentials;
- the harness boundaries in [`docs/harness-boundaries.md`](harness-boundaries.md)
  before touching anything under `.claude/`.

### Working rules

The working rules every repository on the harness shares are
`.harness/agent-rules.md`'s, imported by `CLAUDE.md`, uncommitted work and
the task list's moments among them, and their detail is
[`docs/harness/working-rules.md`](harness/working-rules.md)'s: commits and
their trailer, branch updates, a red `main`, the Dependabot exception,
review threads, a round's touch set, CodeQL alerts, a `.claude/` fix's case
and managed files. Beside them, what only this repository has, and the issue
vocabulary, which `.github/issue-form-gate/` reads from this section:

- **Read before you edit**: the claim you are about to change is usually
  stated more than once.
- **The `commits` job builds each commit but the head**, which `build`
  covers, so `git bisect` meets only commits that compile; a commit changing
  nothing a stage reads builds what its parent did, and is skipped by name
  ([`pipeline-gate`](../.github/pipeline-gate/README.md)).
- **`main` lands by rebase alone**
  ([ADR-155](backend-architecture/adr/ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md)),
  and auto-merge stays off although the ruleset requires status checks
  ([ADR-194](backend-architecture/adr/ADR-194-auto-merge-stays-off-on-its-own-argument-1716-amending-adr-155.md)).
- **`main-red.yml` files `main is red: <workflow>`** for a red push run,
  or comments on the open one, unless one rerun of its failed jobs passes
  or a newer run of it is the one heard
  ([ADR-210](backend-architecture/adr/ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)),
  which for a publish that failed or was skipped behind a failure is one that
  published the same
  ([ADR-396](backend-architecture/adr/ADR-396-a-red-publish-is-rerun-beside-a-newer-run-that-did-not-publish-the-same-3080-amending-adr-210.md),
  [ADR-400](backend-architecture/adr/ADR-400-a-skipped-publish-is-owed-by-the-filters-its-push-matched-3102-amending-adr-396.md)),
  and each issue it files is a record on the *Red main tracker*
  ([ADR-342](backend-architecture/adr/ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md)).
  `main-red-retry.yml`, which a harness sync brings, tries an open one again and
  closes it on a green try, unless a red run no push started stands
  ([ADR-356](backend-architecture/adr/ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)).
- **A recurring cause's check goes in `.github/main-red-guard/causes.json`**,
  which `main-red-guard.yml` runs at merge time; what an entry holds and when it
  is retired is [`pipeline-gate`](../.github/pipeline-gate/README.md)'s.
- **When a gate stands down for a Dependabot pull request is that gate's
  README's**: [`commit-gate`](../.github/commit-gate/README.md) and
  [`locality-gate`](../.github/locality-gate/README.md).
  [`.github/dependabot.yml`](../.github/dependabot.yml) configures
  Dependabot's updates.
- **The issue vocabulary is wider than the label helper**: kind is
  `security`, `bug`, `test-gap`, `enhancement` or `documentation`.
  `gh-issue-create.sh` files no `documentation`, and an `enhancement`, a
  requested change rather than a finding, under its `request` route alone;
  `gh-label-ensure.sh` creates no `enhancement`, since it holds the sweeps'
  labels alone. Area is the tree a finding is in, one tree to a finding:
  `harness` for anything under `.claude/`, its prose included,
  `documentation` for prose and samples anywhere else, and `code` for the
  rest, `src/`, `tests/`, `tools/`, `deploy/`, `.github/` and the root's
  build files among it, with `test` beside `harness` or `code` for a test
  suite. `gh-issue-create.sh` takes it as its third argument and
  `gh-label-ensure.sh` holds each one. The issue form under
  `.github/ISSUE_TEMPLATE/` offers this vocabulary, and
  `.github/issue-form-gate/` holds it there. A severity in
  the body and the label both have to say it: the `## Severity` section of
  a body `gh-issue-create.sh` files, or the form's dropdown, whose answer
  the triager copies onto the label because an answer cannot attach one.
  `documentation` is also one of the form's area choices: an issue
  labelled `bug` and `documentation` is a defect in the documentation, and
  `documentation` is its kind only on an issue that carries no other.
- **Uncommitted work goes in its own commit**, with a body that argues it;
  if it does not belong in the PR being worked on, say so and ask rather
  than decide by deleting.
- **The task list is `.todo/blueprint-backend.md` in the main checkout's
  parent directory**, local and never committed. What it holds and where
  each row sits are `docs/harness/task-list.md`'s; who writes it, when, and
  how it is rebuilt when in doubt are `docs/harness/working-rules.md`'s,
  *Issues and the task list*. It lives
  outside every checkout because Claude Code's isolation refuses a session
  moved into `.claude/worktrees/` with `EnterWorktree` every path in the
  main checkout outside that worktree, and admits one that no checkout
  contains. The main checkout's root may hold `TODO.md`, gitignored, as a
  link to it for the user's editor; a session never writes through the
  link, and the edit-target guard refuses an editing tool that tries
  (`docs/harness-boundaries.md`, *The edit-target guard*).

## 7. Checklist

```
[ ] Class named (A/B/C/D/E) in the PR body
[ ] Touch set listed there; nothing outside it is edited
[ ] Symbol searched in src/ and tests/, not the value in docs/
[ ] Owning chapter paragraph opened only for Class B or C
[ ] Test written first; smallest suite that can fail is green
[ ] Scaffold tests run after a Catalog change; dogfood if tests/Catalog.*
    changed
[ ] ADR appended only if a rule moved; nothing in it rewritten
[ ] No present-tense count, version or raw value written outside its owner;
    no "since PR-NN"
[ ] No comment added or rewritten that copies an ADR, names a review, a PR
    or a test, or counts what lives elsewhere; a finding against one was
    cut, not appended to
[ ] Appendix D, decision log, lessons, repo map, style guide, testing.md,
    roadmap and CLAUDE.md untouched unless the class names one
[ ] Mutex surfaces this PR needs are named in the issue, or in the touch-set
    row when there is none
```
