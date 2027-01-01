# The pipeline gate

**The claim: [§15.1](../../docs/backend-architecture/15-cicd-deployment.md)'s
staged pipeline is not quietly doing other than it appears to.** Each of its
twelve subcommands is an inventory, and each fails on the ways the pipeline
can go green while running something other than what it shows.

| Subcommand | Refuses | Reads |
|---|---|---|
| `filters` | an immediate child of `src/` or `src/Services/` that no path filter matches — one CI would never rebuild — and a paths-filter step in the `changes` job whose own `predicate-quantifier` key is not `some-with-excludes`, the quantifier without which the `deploy` filter's exclusions are never evaluated and a compose-only change deploys; the key is read, not the text, so the word in a comment does not pass it, and no such step fails. A `src/Services/` that holds `.gitkeep` alone was emptied on purpose, by `tools/remove-service --all`, and passes ([ADR-447](../../docs/backend-architecture/adr/ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)) | those two directories' children, and `ci.yml`'s path filters and its `changes` job's steps |
| `images` | a Dockerfile under `src/`, or under `tests/` where the conformance images' are ([ADR-259](../../docs/backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md), [ADR-275](../../docs/backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)), or under `deploy/observability/` where the alert rules' is ([ADR-279](../../docs/backend-architecture/adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)), that no matrix entry builds, or one with a stage whose base, other than an earlier stage or `scratch`, is named by its tag alone, by a digest with no tag, or on a `FROM` line the check cannot read, a `# syntax=` frontend named the same way, or a Dockerfile with no `FROM` ([ADR-221](../../docs/backend-architecture/adr/ADR-221-every-images-base-is-pinned-to-its-index-digest-beside-its-tag-2166-item-7.md)), and an entry whose Dockerfile is missing or whose filter is undefined, not exported by the `changes` job, or does not match that Dockerfile's path; and an `images` job whose job-level `if:` is anything but the split from `publish-images`, which would leave a skipped job's matrix name unexpanded on a pull request or build every image twice on `main`; a `publish-images` job its own condition does not keep to a push or dispatch on `main`, that keeps a matrix of its own, or whose `docker build` is not the line `images` runs ([ADR-197](../../docs/backend-architecture/adr/ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)); and a build step in either with no SBOM step after it reading the reference it tags under the same `if:` ([ADR-071](../../docs/backend-architecture/adr/ADR-071-every-image-carries-an-sbom-and-signing-waits-on-a-registry.md)); a step in either that may fail, other than the upload of a retry's record, with no `id`, no `image_retry.sh note` under its failed outcome after it, or no second attempt after that which runs under the same outcome and does what the first does, an SBOM step's `artifact-name` aside, a second attempt that may fail being held to the same, so the last may not, or a step line in either it cannot read, which would hide a key such as a flow-style step's `continue-on-error`; and, per build step in `publish-images`, a missing registry sign-in, `docker push`, cosign installer, `cosign sign`, provenance attestation or SBOM attestation after it, one not under the main-push condition, whose filter, ref and push event are each a top-level `&&` term, a signature or attestation by tag rather than the pushed digest, an attestation not pushed to the registry or reading another file than the SBOM step wrote; a `REGISTRY` that differs between `ci.yml` and `deploy.yml`, or a `ghcr.io/` address spelled outside it; a rollout with no `cosign verify` pinned to the `ci.yml`-on-`main` identity, or one that runs after its first `helm` command; a `cosign verify` whose identity or issuer flag, read as a shell word, takes its `-regexp` form, or reads neither this repository's identity nor GitHub's issuer, written in the run or through a variable every `env:` line sets so, and a `gh attestation verify` whose `--repo`, `--signer-workflow` or `--source-ref` does not name this repository, its `ci.yml` and `main`; either of them whose commit flag, `--certificate-github-workflow-sha` or `--source-digest`, does not read the `tag` input, or a verify with no `attested-image` comparison of the image the provenance names ([ADR-404](../../docs/backend-architecture/adr/ADR-404-the-rollout-holds-an-image-to-the-commit-its-tag-names-3099-amending-adr-109-and-adr-201.md)); a verify that records no tag on the digest it verified ([ADR-201](../../docs/backend-architecture/adr/ADR-201-the-rollout-tags-the-digest-it-verified-so-the-prune-keeps-what-a-release-pins-1915-amending-adr-109-and-adr-199.md)); and a `helm upgrade` that passes no `image.digest` or `image.migratorDigest` ([ADR-109](../../docs/backend-architecture/adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)); per build step, no push of the image's `main` tag, one not under the main-push condition, or one before the provenance or the SBOM attestation, a build with no `org.opencontainers.image.revision` label, and a move of the tag with no `git merge-base --is-ancestor`, or one whose answer is not kept and acted on by a `case` whose `1)` arm exits and whose `*)` arm exits 1, or none that reads the tag back from the registry after its push and compares it with the signed digest in an `if [ ... != ... ]` whose own branch exits 1 — each the first exit that arm or branch reaches on every run, not one inside a nested `if`, `case` or loop, nor one right after `&&`, `||` or a pipe, directly or through a line continuation, nor one inside, at any depth, a `{` group such an operator opens or a `(` still open ([ADR-134](../../docs/backend-architecture/adr/ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)); a `docker buildx build`, `bake` or `imagetools create`, `docker image build` or `push`, `docker builder build` or `docker compose build` or `push` in either image job, or a `docker/build-push-action` or `docker/bake-action` step, forms no check here reads; a build step or a `helm upgrade` the parser cannot find fails rather than passing | the Dockerfiles, and in `ci.yml` the image matrix, the path filters, the `changes` job's outputs, the `images` and `publish-images` jobs' keys, conditions and steps and its `REGISTRY`; in `deploy.yml` its `REGISTRY`, the `rollout` job's steps and every `helm upgrade` |
| `shards` | an integration shard that does not exclude every shard above it, which runs those tests twice; one that excludes a namespace no shard above it selects, which runs those tests nowhere; a last shard that selects anything rather than being the remainder, but for `FullyQualifiedName~.` in a shard that is alone; any shard but the last selecting other than one namespace; and a term that is not a `FullyQualifiedName` one over a dotted name, which an OR-ed or parenthesised value is not. `stages` reads the shards as the one directory they land in, so this is the check that can see them | in `ci.yml`, the `integration` job's matrix |
| `actions` | a `uses:` in any workflow, a step's or a reusable workflow's, that names an action by anything but a full commit SHA, GitHub's own `actions/*` included, and a `docker://` image with no digest. A tag can be moved to other code, `paths-filter` decides which gates run, and `publish-images` holds the write and signing grants. A workflow `.harness/manifest.json` names is the harness payload's text, which pins `actions/*` there and reaches this tree only by a sync, so its `actions/*` tags alone are left to the payload | every `.yml` and `.yaml` under `.github/workflows/` |
| `grants` | an `on:` it cannot read, whose jobs it then reads as a pull request's; a `jobs:` it cannot read, whose grants would go unjudged; a job in a workflow a pull request starts, by `pull_request`, `pull_request_target` or either review event, that holds a write grant, its own or the workflow's, and checks out the branch or calls a reusable workflow, unless its own `if:` is false on every pull request's run, which a condition it cannot read as a test of the ref or the event is not, or it is the `gates` job of the managed `gates.yml` and holds `statuses: write` alone ([ADR-310](../../docs/backend-architecture/adr/ADR-310-the-managed-gates-job-posts-commit-statuses-and-the-alert-watches-a-workflow-ahead-of-its-sync-2647-2648.md)); no workflow, or no job holding a grant anywhere, fails rather than passing. It reads what lands: a pull request runs the head's copy of the workflow, and of this gate, so it stops nobody editing either on a branch ([ADR-197](../../docs/backend-architecture/adr/ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)) | every `.yml` and `.yaml` under `.github/workflows/`: its `on:` block's events, under a bare or quoted key, and each job's `permissions:`, `if:`, `actions/checkout` and job-level `uses:`; `.harness/manifest.json`'s files |
| `alerts` | a workflow a push to `main` runs that `main-red.yml`'s `workflow_run` list does not name, one with no `name:` for it to name, and a listed name that no workflow carries or whose workflow never runs on a push to `main`, except a name no workflow carries that `AWAITED_WORKFLOWS` names, whose file is neither present nor in `.harness/manifest.json` ([ADR-310](../../docs/backend-architecture/adr/ADR-310-the-managed-gates-job-posts-commit-statuses-and-the-alert-watches-a-workflow-ahead-of-its-sync-2647-2648.md)), and an `on:` written as a flow mapping, at the key or at an event, or in another form it cannot read; a branch filter's entries are matched as GitHub's globs. `workflow_run` matches by name and a name nothing carries matches nothing without an error, so a workflow added or renamed would go red on `main` unheard ([ADR-155](../../docs/backend-architecture/adr/ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md)); an alert file missing or listing nothing, or no workflow pushed on `main` at all, fails rather than passing; and a `file` job that drops a conclusion a red run ends on, or a `cancelled` run no `read-cancelled` job reads into it ([ADR-196](../../docs/backend-architecture/adr/ADR-196-a-cancelled-push-run-on-main-is-red-unless-a-newer-run-replaced-it-1871-amending-adr-155.md)), and a `rerun` job not kept to a first attempt, or a `file` job that does not file what its rerun did not see pass or is not kept to a first attempt or one a person started, each term read as an `&&` term or an `||` operand of one, so an operator flipped, a term negated or a number widened is a term missing, and an `&&` term in any of the three jobs' `if:` beside those the checks read is refused, since it could keep a job from a run it must hear ([ADR-210](../../docs/backend-architecture/adr/ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)) | every `.yml` and `.yaml` under `.github/workflows/`: its `name:` and its `on:` block's `push` filter, and `main-red.yml`'s `workflow_run` list and its three jobs' `if:`; `.harness/manifest.json`'s files |
| `code` | a `code` filter that is not `**` and exclusions, which would list what is code so that a path nobody listed skips every stage; a `stage-inputs` filter holding an exclusion; a pattern holding glob syntax the gate's own reader does not read; a `code` output that can say false for a push or a dispatch or ignores `stage-inputs`, each of its three terms read as a top-level `||` operand, so a term joined by `&&` or negated is missing; a job-level `if:` on `build`, `integration` or `stage-gate`, which would lose a shard's name or skip what needs the job; a step of those three whose `if:` is not the test of the output alone, so `|| always()` beside it, a `!` before it or an `&&` term narrowing it does not pass, unless it runs on `failure()`, or on `always()` beside a non-empty `hashFiles` or a step output equal to a non-empty value, as `&&` terms with no other beside them, or a step line of those three it cannot read; a line of the paths-filter block that is no filter key, quoted or bare item, alias or comment, whose pattern would go unjudged; an exclusion that is neither a whole tree nor a name at the root; and a path under an exclusion that a C# or MSBuild file names and neither filter counts, which is a stage a pull request changing that file would skip, the search coming from the filter so a new exclusion is scanned; and a tracked path holding a line break, which the pinned action's `**` does not match, so a pull request adding only that file would skip every stage. No such file named, no steps or no filter fails rather than passing | in `ci.yml`, those two filters, the `changes` job's output and those three jobs; the `.cs`, `.csproj`, `.props` and `.targets` files under `src/`, `tests/` and `tools/` and at the root; `git ls-files` |
| `lint` | a `workflows` filter that does not select a new workflow, `.yml` or `.yaml`, a new local action's `action.yml` or `action.yaml`, actionlint's configuration as `.github/actionlint.yaml` or `.yml`, or the lint's own fixture; a `workflows` output of the `changes` job that is anything but that filter's answer; a `workflow-lint` job that does not need `changes`, or whose `if:` is not the test of that output against `false` alone, so a lost answer or a term beside it could skip the lint; and any job that needs `workflow-lint`, whose skip would skip it and every job after it ([ADR-302](../../docs/backend-architecture/adr/ADR-302-the-workflow-lint-runs-only-for-a-change-actionlint-reads-and-no-job-needs-it-2623-amending-adr-202-and-adr-203.md)). No such filter or job fails rather than passing | in `ci.yml`, that filter, the `changes` job's output and every job's `needs:` |
| `runs` | a `dotnet test` that passes `--ignore-exit-code 8`, the runner's refusal of a filter that selected nothing, without `--report-trx` and a `--results-directory` of `./TestResults/` and a stage `stages` floors, so an empty run would be green and uncounted ([ADR-254](../../docs/backend-architecture/adr/ADR-254-tests-run-on-microsofttestingplatform-v2-superseding-the-vstest-adapter-passage-of-121-2389.md)); such a run that does not name the scripts the build writes for its test projects (`WriteTestHost` in `Directory.Build.props`), which carry each project's hang limit and coverage filter; any run that names neither a project nor `--test-modules`, since the launcher then takes the solution and builds a target of each project while it evaluates the others, which can end the run on `Handle is not initialized` before any test, or, with `MSBUILDNOINPROCNODE`, on `ComputeRunArguments`, or let it go on without those arguments; `TESTINGPLATFORM_EXITCODE_IGNORE` anywhere in the workflow, which ignores an exit no command shows; a command it cannot split, and no `dotnet test` at all, fail rather than passing | in `ci.yml`, every `dotnet test` command, a folded `run: >` block read as the one line the shell receives |
| `caches` | a workflow that can build the Keycloak image, whose build stage fetches Maven's whole tree, with no layer cache named: a `docker build` in a step naming `deploy/keycloak/phone-sign-in`, or a Docker build action, with no `cache-from`; a bake whose `set` names none, its own text or the step output it reads; `docker compose build` in any form, for which `compose_build.sh` below stands; and a Compose `up`, `create`, `run` or `watch` without `--no-build`, unless it names other services with `--no-deps`. It reads a workflow's own commands and not what a script they run builds, and finding no cached build at all fails rather than passing | every `.yml` and `.yaml` under `.github/workflows/` |
| `cache-mode` | a workflow that can run a pull request's code on `main`, on any event but `pull_request` and `workflow_call`, and does not set `cache-mode: read`, or a job of it that sets another mode, since a save there is restored by every later run ([ADR-383](../../docs/backend-architecture/adr/ADR-383-the-codeql-query-for-a-poisonable-cache-is-off-and-pipeline-gate-holds-cache-mode-2938-amending-adr-342.md)). Such a workflow has a job, not kept by its `if:` to `github.event_name == 'pull_request'`, that checks out a `repository:` an expression names or a `ref:` other than the run's own commit, `main` or a full SHA; that runs `gh pr checkout`, or a `git` command that takes a commit beside a pull request's ref or an input of the dispatch; or that calls a workflow with such a job, whose input the caller answers for. A form it cannot read counts as one. It reads the workflows' own text and not what a script or an action they run fetches, and finding no such workflow fails rather than passing | every `.yml` and `.yaml` under `.github/workflows/`, and the workflows they call |
| `stages` | a test project in `Platform.slnx` that ran in no stage, one that carries the Integration category and ran no test in the integration stage, a test that ran in two, an empty stage (a skipped test counts toward neither a stage's total nor its project), a stage under its floor, a stage whose results directory was never passed, and a directory naming no stage it knows | `Platform.slnx`, the `.cs` files of its test projects and the TRX files in the three stage result directories |

`stages` counts tests rather than trusting an exit code, because each stage
ignores the runner's exit for a filter that matched nothing
([§12.1](../../docs/backend-architecture/12-test-strategy.md)'s trap), and
`runs` holds every run that ignores it to a directory `stages` reads. The
structural half has two checks. Exhaustive is judged per project: every
project in the solution contributed to some stage, and one that carries the
Integration category to the integration stage itself. Disjoint is judged per
test, by an identity that carries its assembly: one project may put
different tests in different stages, but no test runs twice, and on the
integration stage an overlap is a container set paid for twice. The floor is
the other half, set well under any plausible total on purpose: it gropes for
an order-of-magnitude miss, not a count.

## How it runs

Its suite and `filters`, `images`, `shards`, `actions`, `grants`, `alerts`,
`code`, `lint` and `runs` run in the fast job of [`ci.yml`](../workflows/ci.yml);
`stages` runs after the three test stages. `caches` and `cache-mode` have no
step of their own: the suite asks both of the real workflows.
The suite is negative cases with their positive controls, because a gate
only ever observed green is one nobody has established is looking at
anything.
`docs/testing.md` has the stage invocations `stages` needs in front of it.

`read_cancelled_run.py` and `rerun_red_run.py` live beside the gate and are
not among its subcommands: `main-red.yml` runs them, and the suite here covers
them and pins the path the workflow runs each by. It also covers the step that
hands a new issue to the managed `.github/main-red/record.sh`, and holds the
comment on an open one to the opening and the run link that the managed
`.github/main-red/retry.sh` reads. The second reruns a red first attempt once
and waits for the second
([ADR-210](../../docs/backend-architecture/adr/ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)),
reading a cancelled one with the first; beside a newer run it does so only for
a publish that run did not repeat
([ADR-396](../../docs/backend-architecture/adr/ADR-396-a-red-publish-is-rerun-beside-a-newer-run-that-did-not-publish-the-same-3080-amending-adr-210.md)),
one skipped behind a failure included, by the list `ci.yml`'s `changes` job
keeps of the filters its push matched
([ADR-400](../../docs/backend-architecture/adr/ADR-400-a-skipped-publish-is-owed-by-the-filters-its-push-matched-3102-amending-adr-396.md)).

`leg_projects.py` lives beside it too: each integration shard restores and
builds the solution filter it writes, the test projects holding a class the
shard's `selects` matches, with what they reference, in place of the whole
solution. The analysers are off in that build, since the `build` job runs them
on the same commit. A name that matches by accident costs a build and never a
test, and `stages` refuses a run a carrying project is missing from.

`image_retry.sh` lives beside it for the same reason: the two image jobs run
Build and SBOM through it, and `publish-images` its registry sign-in, Push,
cosign install, Sign, Provenance, SBOM attestation, move of the `main` tag and
version tag of the alert rules' image, again after a failure and a wait, and
`image-retry-report` posts what a leg recovered from on the flaky tests
tracker. A shell command runs under it; an action cannot, so it takes
`continue-on-error`, a `note` step and a second attempt, which `images` holds
in that shape and the suite holds the real workflow to. Each takes two
attempts but Sign, Provenance and SBOM attestation, which write to Sigstore's
public log, Rekor, and take five, each wait longer than the last, ten minutes
in all: on 2026-12-11 about two writes in five failed for nine minutes or more,
which one retry and one rerun of the run did not outlast (#2707, #2719). An
action's attempt that may fail is held to the same shape as the first, so a
chain ends on one that fails the job.
Signing again is safe, as checked against cosign's pinned release: a later
attempt signs with a new key, so Rekor's 409 for an entry it already holds does
not arise, and `cosign verify` passes on any one signature that verifies. The
move of the `main` tag is retried whole and never at its push alone, since a
newer build can move the tag during the wait and only a second reading of it
keeps the move forward
([ADR-134](../../docs/backend-architecture/adr/ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)).

`shard_images.sh` lives beside it too, and runs each pull through
`image_retry.sh`: `pull` takes the images a job's suites start before they run,
and `check` fails the job on one a suite pulled for itself. The integration
shards, `scaffold-build`, `removal-build` and `rename-build` call both, for the reason
[`docs/testing.md`](../../docs/testing.md) gives in *A hung run ends by itself*.

`compose_build.sh` lives beside it as well: it builds a Compose model's services
from the layer cache `compose.yml`'s `layer-cache` job writes, reading it with
no sign-in, for a job that is not given one. A build that ends on a layer the
registry does not serve, or on a registry that does not answer, is tried again
twice, each time after a longer wait
([#3315](https://github.com/alexander-shamray/blueprint-backend/issues/3315)).
One that fails for its own reason is not, and neither is a base image that is
`not found`, since a mistyped tag reads the same. `caches` sends a workflow's
`docker compose build` to it, and `test_compose_build.py` holds what it names.

`merge_current_main.sh` lives beside them for the same workflow's `published`
job. A pull request's run keeps one merge checkout for every rerun, while the
images the job pulls are `main`'s of that hour, so the script first merges
`main` as it is now into the checkout, and the model is the change on that
hour's `main` too ([ADR-331](../../docs/backend-architecture/adr/ADR-331-a-compose-model-starts-on-the-images-already-published-and-a-smoke-leg-holds-it-2720.md)).
A change that conflicts with that `main` fails with a request to rebase.

## What a pull request may skip

`changes` answers `code` from two filters: everything but the trees and root
Markdown no stage reads, and what a stage reads inside those exclusions. A path
nobody listed is code, so a new input costs a build rather than skipping one.
The answer is false only on a pull request. A push run on `main` tests
everything whatever it changed, so a test that starts reading an unlisted file
in a way `code` cannot see goes red there, on the next push, under ADR-155, or
before it in the merge-time guard below.

`commit_builds.py` lives beside the gate for the reason the two above do: the
`commits` job runs it, and it reads the same two filters, so there is one list.
A build's outcome is a function of its inputs, so a commit whose diff from its
one parent touches none of those inputs builds what its nearest built ancestor
built, and is skipped with a line naming it. A merge, a root, an empty diff or
a path it does not know is a build, and a failed git read fails the step. It
is a superset of what compiles: a commit
editing `docs/personal-data.md` builds although only a test reads that file,
because a second list is what would drift. `test_commit_builds.py` runs the
two steps' own text over a scratch repository with `dotnet` stubbed: the one
that decides which commits build and which SDKs they pin, and the loop.

## The merge-time guard

`main_red_guard.py` lives beside the gate because it reads `code`'s two filters.
`main-red-guard.yml`, which `/ship` step 6 starts once on the reviewed head
([ADR-342](../../docs/backend-architecture/adr/ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md)),
runs it from `main`'s copy over the pull request's merge commit, and it answers
two things:

- **`stages`**: whether `code` was false on the pull request's own run, asked of
  the merge's own filters. Where it was, the workflow calls `ci.yml` on the
  merge commit. The call skips the jobs every pull request runs, but for those
  `stage-gate` needs, and whatever publishes.
- **`causes`**: each entry of `.github/main-red-guard/causes.json` whose path
  prefixes the pull request touches. An entry holds `issue`, the recurring
  cause's number; `paths`, a list of prefixes; `os`, one of the three hosted
  runners; and `run`, bash that any failing command ends, in a checkout of the
  merge with .NET and Python set up. The cause's issue adds its entry where it
  has a check and removes it once the cause is gone. The list is read from the
  merge, so a pull request that adds or removes an entry is judged by it.

What runs is decided for the `main` the run was dispatched on. GitHub builds a
pull request's merge again on a push to the branch, on a new merge base or after
twelve hours, and not when `main` moves
([its changelog](https://github.blog/changelog/2026-02-19-changes-to-test-merge-commit-generation-for-pull-requests/)),
so that merge may be of an older `main`. Where it is, the script merges the
reviewed head into `main` in its own clone and judges that, asking the older
merge only whether the pull request's run skipped the stages, since its filters
are nearer the ones that run read. With nothing to run, it passes.

What is to run then runs on the older merge, since the jobs check out a commit
GitHub holds and publishing the one built here would take a write grant. A
notice on the run names the `main` it was built on, and what `main` gained since
is first tested with the change by the push run, as
[§15.1](../../docs/backend-architecture/15-cicd-deployment.md#151-pipeline)
has it. The guard fails, saying that the branch is to be rebased onto `main`, in
two cases alone: the head no longer merges, or `main` has since changed the
`ci.yml` or the list of causes that is to run, which the older merge may lack
the files for.

Given the head it last passed on, it reads only what changed after that head,
but for a cause listed since, and reads the whole again where `main` holds a
commit that head lacks or the clone lacks that head.

Left to `main`'s push run, because no leg of theirs tests what the pull request
touched and skipped: CodeQL of a language it changes no file of, the jobs that
write caches or publish, and the workflows `LEFT_TO_MAIN` names in
`test_main_red_guard.py`, each with its reason. That suite fails on a workflow a
push runs and a pull request does not, on a stage the call would skip or run on
`main`'s tree, and on a grant the caller lacks.
