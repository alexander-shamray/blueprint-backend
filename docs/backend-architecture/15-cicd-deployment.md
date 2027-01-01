# 15. CI/CD and deployment

## 15.1 Pipeline

```mermaid
graph LR
    PR[Pull request] --> SEC[SCA + secret scan]
    PR --> K{What changed?}
    SEC --> IMG
    K -->|source| B[Build + analyse]
    B --> UT[Unit tests]
    B --> IT[Integration tests<br/>Testcontainers]
    UT --> IMG[Build + sign images<br/>api + migrator, same tag]
    IT --> IMG
    IMG --> DEV[Deploy: dev]
    K -->|charts only| TAG[Resolve running tag]
    TAG --> DEV
    DEV --> STG[Deploy: staging]
    STG --> SLO[k6 SLO run<br/>staging]
    SLO --> APP{Manual approval}
    APP --> PRD[Deploy: production<br/>canary]
```

**Scanning runs beside the fork, never after the build.** Downstream of the
image build, it would put `deploy/**` — the directory most likely to receive a
pasted credential — on the only path that skipped it. Neither half needs a
build to run: the secret scan reads the working tree, and the licence gate
reads `Directory.Packages.props` and every `.csproj`, `.props` and `.targets`
against [Appendix B](appendix-b-licences.md) as text. Cheapest and least
dependent waits on nothing. The gate's one question that needs a restore, what
the images publish, is asked in a job of its own beside the build, and no image
is pushed before that job passes.

**That reach is also why this seat is not an argument for central pinning.**
The project files are in the gate's subject precisely because central pinning
is a convention a project can opt out of ([§4.4](04-solution-structure.md)) —
so citing the read as evidence for the convention inverts it. The gate is
early because everything it reads there is text, and it would be just as early
if central pinning were abandoned tomorrow.

**The scan reads the tree and not the diff**, and the difference is one this
node's own position argues for. A diff scan is cheaper and answers a narrower
question — *did this change add a credential* — where the tree answers *does
this branch carry one*, which is the question a merge is about. A credential
added on one branch and merged on another is invisible to every diff scan
downstream of it and visible to this one on the next pull request that touches
anything.

**The workflows are linted beside those gates, and the long jobs start beside
them.** The gates read them as text, which cannot say an expression is
malformed or that a step output is never produced, and the signing steps cannot
run before the first push to `main`. What `actionlint` reads and claims is
[`.github/workflow-lint/`](../../.github/workflow-lint/README.md)'s. The build
and test stages do not wait for any of the four sub-minute gates, which would
queue them twice; a red gate fails the run and holds back `stage-gate` and
every job that needs it
([ADR-202](adr/ADR-202-the-build-and-test-stages-start-beside-the-sub-minute-gates-1954-amending-15-1.md)),
but for the lint, which skips for a change none of whose paths it reads and
so holds back no job, only the merge
([ADR-302](adr/ADR-302-the-workflow-lint-runs-only-for-a-change-actionlint-reads-and-no-job-needs-it-2623-amending-adr-202-and-adr-203.md)).

> **The diagram is the target pipeline, and this repository runs the left half
> of it.** Everything up to and including the image build is live: both
> halves of the first node, the fork, the build, the three test stages and one
> `docker build` per changed service — two, where the service has a migrator
> (§15.2). **Each image gets an SBOM, and on `main` it is also pushed to GHCR,
> signed keyless and attested by digest**
> ([ADR-109](adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md),
> which amends
> [ADR-071](adr/ADR-071-every-image-carries-an-sbom-and-signing-waits-on-a-registry.md)):
> a pull request builds and inventories and pushes nothing, its image jobs
> holding no write grant while its branch's code runs
> ([ADR-197](adr/ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)),
> and the rollout verifies the signature before Helm runs. The only other thing
> `main` publishes is packages, a node the diagram does not draw: the
> `publish-packages` job, after the test stages and the `packages` job's pack,
> pushes to GitHub Packages each of the AI assistant's two NuGet packages whose
> project changed
> ([ADR-149](adr/ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md))
> and, as one set, the building blocks a service is built from, when one of
> those blocks, a root file they are packed from or the alert rules changed
> ([ADR-263](adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md),
> [ADR-279](adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).
> No `Deploy:` node is live: there is no dev, staging or production environment,
> which is why §15.5's canary is `workflow_dispatch` only and why the k6 SLO
> run, the node after staging, waits on an environment this repository does
> not have. It has been made only locally, and
> [§13.7](13-observability.md) says what that number is. Naming the split here
> is cheaper than letting a reader infer from a green pipeline that a deploy
> happened.

**`main` is tested after a merge as well as before it.** A pull request lands
by rebase without first being brought up to date with `main`, so two that are
green on their own can be red together, and the push run on `main` is the first
run that tests them together, but for what the guard below runs.
`.github/workflows/main-red.yml` watches every workflow a push to `main` runs,
files a tracker issue when a push run goes red or comments on the open one, and
`pipeline-gate alerts` holds its list to those workflows, and to one a harness
sync has yet to bring
([ADR-310](adr/ADR-310-the-managed-gates-job-posts-commit-statuses-and-the-alert-watches-a-workflow-ahead-of-its-sync-2647-2648.md)).
A red `main` is reverted before it is fixed forward
([ADR-155](adr/ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md),
which names the pull-request checks a push does not run again). A cancelled
push run is red too unless a newer run replaced it or it has no job, and one
cancelled by hand owes no revert
([ADR-196](adr/ADR-196-a-cancelled-push-run-on-main-is-red-unless-a-newer-run-replaced-it-1871-amending-adr-155.md)).
A red first attempt that no newer run on `main` stands in for has its failed
jobs rerun once and noted on the flaky tests tracker, and is filed unless the
second attempt passes or a newer run replaced it; one whose newer runs cannot
be read is filed at once
([ADR-210](adr/ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)).
For a publish that failed, or was skipped behind another failed job, a newer run
stands in only where it published the same image or package
([ADR-396](adr/ADR-396-a-red-publish-is-rerun-beside-a-newer-run-that-did-not-publish-the-same-3080-amending-adr-210.md),
[ADR-400](adr/ADR-400-a-skipped-publish-is-owed-by-the-filters-its-push-matched-3102-amending-adr-396.md)).
While that issue is open, `.github/workflows/main-red-retry.yml`, which a
harness sync brings, tries the failed jobs again within a bound and closes the
issue on a green try, but for the cases that record's notes give; any other
close, but for the one on a newer green push run they give too, is a person's or
a pull request's
([ADR-356](adr/ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)).
Each issue filed is also a record on one tracker, where a cause that recurs
shows, and the stages a pull request's own run skipped are run on its merge
commit just before `/ship` lands it, by `.github/workflows/main-red-guard.yml`
([ADR-342](adr/ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md)).

Only services whose files changed are built and deployed. Path filters are what
make a monorepo practical at this size. They are the `changes` job's, in
`.github/workflows/ci.yml`, which holds every service's entry; one service's
stands for the others here, each of which repeats its three lines, and a
service that compiles another's file adds the fourth argued below
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names it):

```yaml
- name: Detect changed services
  id: changes
  with:
    # Without this, negated patterns are silently ignored: the default
    # quantifier ('some') never evaluates the exclusion below.
    predicate-quantifier: 'some-with-excludes'
    filters: |
      # Inputs every deployable compiles, including the three repo-root files.
      inputs: &inputs
        - 'Directory.Build.props'
        - 'Directory.Packages.props'
        - 'global.json'
        - '.dockerignore'
        - '.editorconfig'
        - 'src/BuildingBlocks/**'
        - 'tests/Platform.*/**'
      # What every service shares: the inputs less the assistant's two blocks.
      shared: &shared
        - *inputs
        - '!src/BuildingBlocks/Common.Assistant/**'
        - '!src/BuildingBlocks/Common.Assistant.Anthropic/**'
      <service>:
        - *shared
        - 'src/Services/<Service>/**'
        - 'tests/<Service>.*/**'
      # The gateway is a deployable like any other — its own image
      # (§15.2), its own chart (§15.3), its own Program.cs and route
      # file. Left out of this list, a change to that route file is never
      # rebuilt — and the route file is the one place in the platform
      # where a policy name is resolved at startup rather than at a call
      # site (§10.2), so a bad one is a host that refuses to boot on the
      # first deploy that does build it.
      gateway:
        - *shared
        - 'src/Gateway/**'
      bff:
        - *inputs
        - 'src/BFF/**'
        - 'src/Services/<Service>/<Service>.Api/Protos/**'
      # A chart or values change produces no new image and must still
      # reach the cluster (§15.1's "a config-only deploy needs a tag it
      # did not build"). deploy/compose/** is excluded because it reaches
      # no cluster; deploy/helm/** has a workflow of its own and is not
      # excluded, because a chart change has to roll.
      deploy:
        - 'deploy/**'
        - '!deploy/compose/**'
```

The step's action, `dorny/paths-filter`, is a third party's, so it is pinned to
a commit and never a tag: a tag can be moved to other code, and
`pipeline-gate actions` refuses one.

**Every input shared by every service is in `shared`.** The three repo-root
files are there because a version bump in `Directory.Packages.props` changes
every binary the pipeline produces (§4.4) and matches no service path —
without them, the one change the pin file exists to control is the one change
CI never rebuilds or retests. `.dockerignore` is an input to every
`docker build .` and to nothing the solution build can check: excluding a
copied project there is a broken image, and un-excluding a local secret is one
with credentials in it. `.editorconfig` is copied into the publish stage by
every application Dockerfile, and ADR-019 makes it a build input rather than
an editor hint. The contract suite (§12.6) guards compatibility between
services, so it belongs to all of them; owned by none, it would run for none.

**Two filters reach into another service's tree, and each names a file its
deployable compiles.** In the reference domain, Web.Bff compiles Catalog's
`pricing.proto`, Notifications' `devices.proto` and `preferences.proto`,
Inventory's `stock.proto` and Ordering's `regular_purchases.proto` as linked
source files (§9.7) and its Dockerfile copies all four paths, so a proto-only
change alters what the BFF ships, and without those paths in its filter would
not build it;
Shipping's images copy Ordering's `Protos/` on the same terms, and its filter
names that path too
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)).
That is the filter rule stated below — a file that can change what a
service ships belongs in its filter — applied to the hosts that compile
another service's file, and it is easy to omit precisely because a
filter otherwise reads as "this service's own tree".

**A filter list is a deployable inventory, and it drifts the way inventories
do.** Every path under `src/` must be matched by **some** filter — the
deployables (`Gateway`, `BFF`, and each directory under `Services/`) by their
own, and `BuildingBlocks` by `inputs`, which `shared`, the anchor every
service inherits, takes whole but for two blocks. Three filters are not
deployables and serve the `packages` and `publish-packages` jobs:
`building-blocks` matches what the published set is packed from
([ADR-263](adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md))
and what the alert rules' image copies, whose matrix leg reads it too, since
the two share a version
([ADR-279](adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)),
and `assistant` and `anthropic` match the AI assistant's two building blocks,
whose NuGet packages those jobs check and push
([ADR-149](adr/ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md)),
and `shared` excludes those blocks
([ADR-150](adr/ADR-150-the-assistant-packages-version-rule-is-checked-on-the-pull-request-and-their-blocks-leave-the-shared-filter-1447-amending-adr-149.md)),
which only the BFF's image holds, so `bff` takes `inputs` instead: a negation
wins under `some-with-excludes`, so no filter can name back what an anchor it
takes excludes
([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)).
Everything under `deploy/` except
`deploy/compose/**` is matched by `deploy` — `deploy/helm/**` included, whose
own workflow renders the charts but deploys nothing. Charts are deliberately
not attached to a service, because a chart change deploys without building and
takes the second path through the pipeline — and the Compose tree is
excluded because it reaches no cluster, so a compose-only change must not
roll one.

The check is one line of CI and worth more than the convention it replaces:
assert that every immediate child of `src/`, and every immediate child of
`src/Services/`, appears in at least one filter — and fail on the one that does
not. Both halves are needed, because the two failures look nothing alike. A
missing top-level entry leaves a whole deployable such as `src/Gateway/**`
unfiltered, and CI never rebuilds it. A missing entry *under* `Services/` is
quieter still: the parent directory is spoken for by its siblings' filters, so
the inventory looks complete right up until that one service stops being
deployed.

`tests/<Service>.*/**` covers `<Service>.TestSupport` as well as the three test
projects, so a service's test helpers belong to that service and not to
`shared`. A sibling's fixtures are not something a service compiles against,
and putting them in `shared` would redeploy every service whenever anyone
touched another service's test data builders.

**There is no smoke stage after the dev deploy**, for the reason E2E is absent
from [§12.1](12-test-strategy.md): a gate nobody has defined is a gate that
gets configured to pass. The readiness probes ([§13.5](13-observability.md))
already gate the rollout — a pod that fails `/health/ready` never takes
traffic — so a separate "smoke test" step would re-assert what Kubernetes has
already enforced, or assert something nobody has written down. **That argument
rests on a probe that can fail**: an empty predicate set is a passing
predicate set, so a host whose readiness checks were never wired up — or that
lost them in a refactor — would answer `/health/ready` with 200 while it could
reach nothing. `MapCommonHealthEndpoints` refuses to start such a host unless
it declares that it owns no *readiness* dependency (§13.5), which is what
makes the probe a gate rather than a formality. The first real gate after dev
is the k6 SLO run against staging, which names its tool, its target and its
assertions (§13.7) and **waits on a staging environment that does not exist
here**: it is `deploy/observability/slo/slo.js`, and it fails on
an **absent** series as well as on a breached one — a target with no data is
the same silence §13.6 spends a callout on, and reading it as "nothing wrong"
would turn this stage into the gate configured to pass that this paragraph
opens by ruling out.

**Six** `deploy/**` artefacts are exercised by CI directly rather than
deployed, one per subtree, each in its own path-filtered workflow. **None is the
smoke stage ruled out above**: all six deploy nothing and assert only what a
chapter already defines.

> **A count in prose is a claim to reconcile.** This one is a number rather
> than a list because the paragraphs below are the list — each names one
> subtree and what its gate asserts — so a sixth subtree that reached this
> section without a paragraph would be visible here in a way a missing row in
> a table is not.

The first is the Compose file. A path-filtered workflow
(`.github/workflows/compose.yml` owns the list) runs `docker compose config -q`,
then `up --wait` — which fails if any healthcheck never passes, or a container
exits before the wait completes — then holds the local Grafana's loaded rules
and dashboards to `deploy/observability/`, then `down -v`. It is what makes
[§14.2](14-local-development.md)'s "Compose runs in CI" true.
A job beside it starts the same model on the published images, as a sibling's
CI does ([§14.1](14-local-development.md)).

The second is the Helm tree. `.github/workflows/helm.yml`, path-filtered to
`deploy/helm/**`, runs `deploy/helm/smoke.sh`, which resolves the charts'
`file://` dependencies, lints each one, and then renders every one and asserts
what comes out: three probes per workload, a memory limit and no CPU limit, the
hook annotations of [§7.4](07-persistence.md), the ConfigMap/Secret split of
§15.4, and a client secret on each of the charts whose host calls out under
a grant of its own and on none of the others (§11.5,
[ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)).
Rendering only — no cluster is reached, so schema validation against a live API
server is named in the script as not covered. It stays a deploy-time gate, but
for the throwaway cluster [the cluster run](../../tools/cluster/README.md)
installs the charts on.

The third is the observability tree. `.github/workflows/observability.yml`,
path-filtered to `deploy/observability/**`, runs
`deploy/observability/check.py`, which pairs
[§13.9](13-observability.md)'s runbooks with §13.6's alerts in **both**
directions, asserts that every metric a loaded rule or a dashboard panel reads
is one this platform actually publishes, asserts that every metric in the
*awaiting-signal* file is published by nothing — the check that makes that file
self-clearing — and asserts that every service hosting §9.4's dispatcher either
publishes the outbox gauges or carries a stated exemption, which is the one
gap the metric-name checks structurally cannot see. Stdlib Python over text, so
it needs no restore and runs on the licence gate's terms. It reaches no
Prometheus and no Grafana, and it does not evaluate a rule: a second job of the
same workflow does, with the `promtool` inside the image §14.1's Compose stack
pins, over `platform-alerts.test.yaml`'s cases.

The fourth is the canary tree. `.github/workflows/deploy.yml`'s `check` job,
path-filtered to `deploy/canary/**` and to the inputs its plan reads, named
below with the other filters, runs that tree's own suite and
`canary.py check`, which asserts §15.5's ladder climbs and ends at 100, that
the rollout's absolute thresholds are [§13.6](13-observability.md)'s alert
thresholds **read out of the rules file rather than restated**, that each
workload's `serviceName` is an entry assembly this solution actually builds —
§13.2 takes `service.name` from `ApplicationName`, so a query spelled from the
deployment's vocabulary matches no series, and a host's release under a
chart of its own reports the `telemetryName` its chart sets — and that every
metric its queries read is vouched for as
[`deploy/canary/README.md`](../../deploy/canary/README.md) states: by a loaded
alert the observability gate has proved published, or, for MassTransit's
series, on
[ADR-047](adr/ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md)'s
terms. It reaches no cluster and no Prometheus, and the weight arithmetic and
the promote/rollback decision have a suite because they are the parts a workflow
cannot be trusted with.

The fifth is the Keycloak realm gate
([ADR-042](adr/ADR-042-the-deployed-realm-is-checked-at-deploy-time.md)).
`.github/workflows/realm.yml`, path-filtered to `deploy/keycloak/**`, runs that
tree's own suite, `realm_check.py inputs` and
`realm_check.py check --kind local`, which asserts
[§11](11-identity-authorization.md)'s token obligations against
`deploy/compose/keycloak/realm-export.json`: `accessTokenLifespan` equal to the
`AccessTokenLifetime` `Common.Web` declares — **read out of that declaration
rather than restated** — no client-level `access.token.lifespan` override, no
client enabling the implicit flow, and `use.refresh.tokens` false on §11.2's
browser client with `standardFlowEnabled` true beside it.

**It is the first of two whose gate also reads a subject this repository
holds no copy of.** The same predicate runs in `deploy.yml`'s rollout job, over
the realm a deployment is about to be rolled onto — fetched through Keycloak's
admin API by `read_admin.py`, under the `production` GitHub Environment, and
judged before the rollout changes anything. **Which realm that is comes out of
the chart rather than out of a variable beside it** — `helm get values` answers
what the release is running with, and `realm_check.py authority` splits its
`identity.authority` into the server root and the realm name, so the realm
checked and the realm installed cannot be two realms. **The origin is pinned
where the realm is derived**, because the fetch authenticates to it: an
authority is a value held in the cluster, and deriving *where to send a client
secret* from one would hand that decision to whoever can edit a release.

**The same predicate runs a third time, and the third moment is the one a
rollout cannot be.** `realm.yml`'s `deployed` job runs it hourly and on
`workflow_dispatch`, under the same `production` Environment, over every
workload the canary plan lists — read out of `canary.py workloads` rather than
restated — deriving each release's realm from `helm get values` exactly as the
rollout does. A red run **files a tracker issue** rather than paging, labelled
`security` and `critical`, or comments on the one already open: nothing in
§13.6 fires it, and an issue stays open until somebody closes it where a
notification is read once
([ADR-043](adr/ADR-043-the-deployed-realm-is-checked-between-rollouts.md)).
The job is opted in by a repository variable, because an hourly job in a
repository with no Environment would go red twenty-four times a day for want
of a cluster, and that guard reads a configuration rather than a runtime
failure — which is the skip this repository refuses, and the difference.

**That is also what the CI half is for.** A deploy-time check nothing has ever
executed is a check nobody has established is looking at anything, and the
local realm is the one subject available to establish it on.

**The kind is an argument with no default**, because one obligation inverts
between the two — §11.2's password grant is on in the local realm and off in a
deployed one — and a check that guessed would pass a production realm on the
local realm's terms.

> **The same subtree holds a second artefact, and it is not a seventh.**
> [ADR-303](adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)'s
> authenticator is a Maven project under `deploy/keycloak/phone-sign-in/`,
> and `.github/workflows/phone-sign-in.yml`, path-filtered to it, builds its
> image, whose build stage runs its unit tests, from the `keycloak` tag of
> Compose's layer cache, which Compose's own `layer-cache` job writes from
> `main` alone
> ([ADR-307](adr/ADR-307-the-compose-layer-cache-is-pruned-of-its-untagged-versions-2638-amending-adr-199-and-adr-200.md)).
> This section counts subtrees,
> as the broker gate's callout below says, so it is the realm subtree's
> second workflow; Compose's smoke builds the same image, and
> `Keycloak.PhoneSignIn.Tests` drives it in the solution's integration stage.
> No chart installs it, so it deploys nothing either.

The sixth is the object store check
([ADR-110](adr/ADR-110-the-deployed-object-store-is-checked-between-rollouts-985.md)).
`.github/workflows/object-store.yml`, path-filtered to `deploy/objectstore/**`,
runs that tree's suite, which holds `store_check.py` to a local server answering
as a store configured to taste. Its `deployed` job runs the check daily and on
`workflow_dispatch`, under the `production` Environment: with each of
[§10.8](10-api-gateway.md)'s two credential pairs it asks the deployed store to
delete a key nothing holds and to list the bucket, and fails the run unless
every answer is `AccessDenied`. Before those, the BFF's pair writes an empty
object under `uploads/` and the attaching service's reads it back, and the run
fails unless both are allowed, so a bucket the pairs have no grant on is not a
pass
([ADR-148](adr/ADR-148-the-object-store-check-writes-a-sentinel-with-the-bffs-pair-and-reads-it-back-with-catalogs-1221.md)).
It is opted in by a repository variable, on the realm job's reasoning, and a red
run files a tracker issue or comments on the open one ([ADR-111](adr/ADR-111-a-red-object-storeyml-run-files-a-tracker-issue-or-comments-on-the-open-one-988.md)).
A green run then requests a monitor's URL, so a schedule that stops is heard as
silence, and `provision.py` sets what the Environment needs
([ADR-114](adr/ADR-114-the-object-store-check-sends-a-heartbeat-and-is-provisioned-by-a-script-995-996.md)).

**Five of the six filters name files outside their own tree**, and none is an
oversight — each names an input its gate actually reads. Compose's names the
files it mounts from `deploy/observability/`, the Keycloak build context it
builds from `deploy/keycloak/phone-sign-in/`
([ADR-303](adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)),
and what a host's healthcheck reads: the probe, the endpoints it asks and the
files that bind each host's port. The Helm one is below; the observability
one names `src/**`, because deciding whether an alert's signal exists means
reading every instrument declaration in C#, and
`docs/runbooks/**`, because a renamed runbook is an alert with no procedure
behind it; the canary one names `deploy/helm/**`, because its plan asserts each
workload's chart exists and reads its strategy and service name from the
chart's values, `src/**`, because it
checks each `serviceName` against a real entry assembly,
`deploy/observability/**`, because it takes §13.6's thresholds out of the rules
file rather than restating them, and `Directory.Packages.props`, because the
MassTransit series its plan reads are held to that pin
([ADR-047](adr/ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md),
[ADR-142](adr/ADR-142-the-canarys-masstransit-check-holds-the-series-table-to-a-list-of-verified-versions-supersedes-the-single-version-rule-of-adr-047.md));
the realm one names
`src/BuildingBlocks/Common.Web/AuthenticationExtensions.cs`, because the
lifetime every realm owes is read out of `AccessTokenLifetime` rather than
restated, `deploy/compose/keycloak/realm-export.json`, because that file is
its subject in CI, and `deploy/canary/**`, because its scheduled job loops
over the plan's workloads to find every release it judges
([ADR-043](adr/ADR-043-the-deployed-realm-is-checked-between-rollouts.md)).
The observability, canary, realm and Helm filters, and the broker gate's, also
name `deploy/workflow_paths/**`, the reader their gates import.
**None of the four keeps that list in its own YAML**, and the sixth filter
names its own tree and its workflow alone, because its gate reads nothing
else.
`smoke.sh`, `check.py`, the canary's `repo_gate.py` and `realm_check.py` each
declare `SOURCE_INPUTS` beside the reads, and each asserts that both of its
workflow's triggers cover every entry — a copy of a list drifts exactly as a
copy of a number does, and the assertion itself is held once, in
`deploy/workflow_paths`
([ADR-132](adr/ADR-132-the-workflow-paths-cover-inputs-check-is-held-once-in-deploy-workflow_paths-1082-used-by-four-python-gates-and-smokesh.md)). All four gates also assert the reads direction — every file the
gate opens is in the list, the canary's in its suite, `test_repo_gate.py` —
which is the shape the second callout below argues for.

> **A fifth copy of that pattern exists and is not one of the four above, which
> is why ADR-042 calls `realm_check.py` the fifth.**
> `deploy/compose/rabbitmq/check_permissions.py` declares `SOURCE_INPUTS` too,
> and it sits *inside* the compose subtree rather than beside it — this section
> counts subtrees and their filters, so the broker gate is covered by Compose's
> row and has none of its own. Two counting bases, both correct, and stating
> which is which here is cheaper than a reader reconciling them from two
> documents.

> **A list checked against a workflow cannot see the read it omits.** The
> trigger assertion compares the workflow with the entries `SOURCE_INPUTS`
> already holds, so a gate cannot see a read it was never told about: a canary
> list that left out `deploy/observability`, which two of its checks open,
> would make retuning an alert threshold a green pull request on the gate that
> exists to keep the canary from being tuned looser than the alert it would
> then page about. What closes it is a test whose subject is the reads rather
> than the list — the same shape as asserting a parser found anything at all.

Each of the Helm filter's outside paths is an input `smoke.sh` actually reads:

- §10.2's route file and the BFF's hop files, `PricingHop.cs` among them,
  which hold their destination hosts as literals on the stated grounds that
  "the host is the Kubernetes Service name" — so renaming a destination
  without them is a green pull request that breaks the next deploy;
- each deployable's source, named by its descriptor, and the
  `appsettings.json` in it that declares the Kestrel endpoints its Service
  forwards to — so moving an h2c listener off 8081 would otherwise leave a
  Service pointing at a closed port with every assertion still passing;
- `Common.Web`'s `HealthCheckExtensions.cs`, which maps the three probe
  paths — the charts are the manifest `Common.Web.Tests`'
  `HealthEndpointTests` warns about by name, "a manifest no compiler reads",
  so the gate reads the routes from that file rather than holding a fourth
  copy of them;
- `.gitattributes`, which pins this tree to LF — without it a CRLF template
  renders a CR onto every line and the script's anchored greps match nothing on
  a Linux runner;
- `deploy/canary/`, whose descriptors are the charts the script renders and
  what each is held to — so a rollout can only target a chart that exists and
  renders a canary track, and the two halves of that agreement fail from
  either side rather than at deploy time.

**This passage is an argument, not an inventory.** The list lives once —
`SOURCE_INPUTS` in `smoke.sh`, beside the reads it describes — and the gate
asserts that **both** of the workflow's triggers cover every entry, because a
merged change that skips the gate on `main` is the same defect one branch
later. What belongs here is why each kind of input matters, which is what the
bullets above give.

`BuildingBlocks` appears under every service, so a change there rebuilds
everything. That is correct, and it is also the reason to keep those projects
small. The one exception is a change inside the AI assistant's two blocks,
which rebuilds the BFF alone, the one image that holds them (ADR-151, above).

**The filter answers a narrower question than the pipeline asks.** "Which
service's source changed" is not "what must be rebuilt, retested and
redeployed" — the two diverge for every file that is not under
`src/Services/<Service>/`, which is precisely the set §4.4 spends a section
arguing for. The rule that keeps them aligned: **if changing a file can change
what a service ships, that file belongs in that service's filter.**

### A config-only deploy needs a tag it did not build

The `deploy` filter fires on a chart or values change, which skips the image
build — and `helm upgrade` then has no tag to pass. `values.yaml` leaves
`image.tag` empty on purpose and `commerce.require` refuses to render without
it (§15.3), so what an unsupplied tag produces is a failed upgrade rather than
a version nobody chose in a job nobody thought was a release. Reading the
running tag back out of the cluster is what that refusal obliges this job to
do.

**The release is named for the workload, not for the service**, as
`deploy/helm/README.md` names it when it installs one by hand. The canary's
rollout drives `helm get values`, `helm upgrade --install` **and**
`kubectl scale deployment` from one string, and the last of those must be the
Kubernetes object name (`workload.name`). A release called `ordering`
would make `helm get values ordering-api` empty, and the canary would install
against chart defaults: a pod pointing at the wrong authority and the wrong
database, which is precisely the failure driving the canary from the stable
release's values exists to prevent. So the release name *is* `workload.name`,
here and in §15.3, and one identifier does both jobs.

The tag already in the cluster is the only correct answer, so read it back:

```yaml
- name: Resolve the running tag
  if: steps.changes.outputs.deploy == 'true' && steps.changes.outputs.ordering == 'false'
  run: |
    TAG=$(helm get values ordering-api -n "$NAMESPACE" -o json | jq -r '.image.tag')
    # Fail rather than default. A config deploy that cannot say which image is
    # running is a config deploy that must not proceed.
    [ -n "$TAG" ] && [ "$TAG" != "null" ] || exit 1
    # The OCI tag grammar, matched against the whole value. Whoever can edit a
    # release writes this string, and a newline in it would add lines to this
    # job's environment for every later step.
    [[ "$TAG" =~ ^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$ ]] || exit 1
    echo "IMAGE_TAG=$TAG" >> "$GITHUB_ENV"
```

The invariant is worth stating because it is easy to lose: **a config-only
deploy must not change the running image.** It goes through the same
`helm upgrade`, the same canary (§15.5) and the same migration hook ([§7.4](07-persistence.md))
— the hook is a no-op when the migrator image and its migrations are unchanged,
which is exactly why the hook has to be idempotent rather than merely correct
once. A release's own overrides are the exception: the canary takes the ones the
stable release holds, so a change to them is an upgrade of that release and
climbs no rung
([ADR-348](adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)).

## 15.2 Container images

Each deployable's image is built from the Dockerfile beside its project, and
`src/Services/<Service>/<Service>.Api/Dockerfile` is the one this section reads
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names the service whose copy it is).
Its build stage starts from the SDK tag naming the exact patch `global.json`
pins (§4.4), so a bump there is a bump here, in the same change.
**Every stage's base, and the frontend a `# syntax=` line names, carries its
digest beside its tag**, so a tag pushed over reaches a build only as a pull
request, and `pipeline-gate images` refuses either named by its tag alone
([ADR-221](adr/ADR-221-every-images-base-is-pinned-to-its-index-digest-beside-its-tag-2166-item-7.md)).

**Project files are copied before the source, so the restore layer survives
source-only changes** — a `COPY` of the whole trees before restore re-keys
that layer on every `.cs` edit. `global.json` is first among them: with it
copied in, a tag that has drifted off the pin is a restore error rather than a
silently different set of analysers in the one build whose output ships.

**Every project in the transitive closure gets a line, and a missing one fails
four steps later.** `dotnet restore` writes each project's own
`project.assets.json`; a `.csproj` absent when it runs is not restored, and
the `--no-restore` publish then fails with `NETSDK1004` naming a project the
Dockerfile never mentions. So a new `ProjectReference` anywhere in the chain is
a line there too, and §15.1's `images` job is what says so — it builds every
image a changed service ships, api and migrator alike, so a missing line fails
on the pull request that added the reference. `.editorconfig` rides with the
source rather than the restore inputs: it is a build input under ADR-019
(`EnforceCodeStyleInBuild` reads it), and without it the publish would enforce
a weaker style policy than every other build.

**A conformance image is no deployable's.** A protocol's suite is a test
project with a Dockerfile beside it, under `tests/`, and a leg of the same
matrix, so it is built, pushed, signed and attested as every image is and
`pipeline-gate images` holds its Dockerfile to the same rules. No chart
rolls it and the rollout never verifies it: whoever pulls it into another
repository verifies it there
([ADR-259](adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md);
[Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names each).

**The alert rules' image is no deployable's either.** `observability-rules`
holds files and runs nothing, a leg of the same matrix built from
`deploy/observability/Dockerfile`. It starts from `scratch`, so it has no base
to pin and nothing this section says of a base or a restore applies to it. It
alone reads the build's `SET_VERSION`, and it alone is tagged with a version
beside its commit and `main`: the building blocks', because a rule is silent
without the instrument it reads
([ADR-279](adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).

**Every image's restore takes turns at one NuGet HTTP cache.** The restore
runs under a BuildKit cache mount, `id=nuget-http-cache` with
`sharing=locked`, that every image built on one builder shares, and
`NUGET_HTTP_CACHE_PATH` points NuGet at it. A change to a restore input every
image copies, `Directory.Packages.props` among them, re-keys every image's
restore layer at once, so without the mount a full-stack `up --build` (§14.1)
opens every restore against `api.nuget.org` at the same moment, a burst that a
slow network or Docker Desktop's DNS proxy fails as one.
Under the lock the first restore downloads and the rest read what it left, for
as long as NuGet keeps a cache entry fresh: minutes, not days, so a rebuild the
next day downloads again, still one restore at a time. The mount holds the
HTTP cache and not the global packages folder, so the packages still land in
the restore layer: the `--no-restore` publish never reads the mount and runs in
parallel, and a cached restore layer beside a pruned mount loses nothing. A
mount of the global packages folder would keep packages across days, but the
publish would then need the mount too, in the restore's `RUN`, and every
publish would wait its turn behind the lock. §15.1's `images` job keeps no
BuildKit cache between runs, so it neither gains nor loses by the mount.

The final stage is the runtime image:

```dockerfile
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:<digest> AS final
WORKDIR /app
COPY --from=build /app/publish .

# Chiselled images ship no shell and run as a non-root user by default.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "<Service>.Api.dll"]
```

Chiselled base images contain no package manager and no shell, which removes
most of the CVE surface that routine scans would otherwise report. The trade-off
is that `kubectl exec` into a running container gives you nothing — debugging
uses ephemeral debug containers instead.

The tag is `-extra`, and the suffix is load-bearing: the plain chiselled image
runs in globalization-invariant mode, and `Microsoft.Data.SqlClient` refuses to
open a connection under it — `Globalization Invariant Mode is not supported`,
at the first query rather than at build. Every service here talks to SQL
Server, so every image takes the variant. What `-extra` adds is ICU and
tzdata, nothing else; the shell and the package manager stay gone.

**One image opens no connection at all** — the gateway's
([§10.1](10-api-gateway.md)) — so the sentence above is the reason for every
other image and not for that one. Every other deployable builds **two**, a
host and a migrator, and both talk to SQL Server: each service by §4.1, and
the BFF because its projection is a schema of its own
([ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)).
A service with two hosts on one database builds **three**, the two hosts and
the one migrator they share, so its second host's image has no migrator of
its own
([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)).
The gateway takes the variant for uniformity: one base across the platform
means what a host does with a culture-sensitive comparison never depends on
which suffix somebody picked for its image, and the saving from dropping ICU
on one deployable does not pay for a second answer to that question.

### Every service builds a migrator's image beside its host's

The migration job (§7.4) is a Helm `pre-install,pre-upgrade` hook, so its image
must exist **before** the deploy that uses it. A pipeline that builds only the
API image fails at the first step of every release, pulling a tag CI never
pushed.

**Both halves of that annotation, and the shorter spelling is a first deploy
that never migrates.** Helm runs `pre-upgrade` on `helm upgrade` and
`pre-install` on `helm install` — they are different events, not a range — so a
hook registered for the second alone is skipped on the release that creates the
namespace, and the first pods start against a database with no schema. That is
the exact moment §7.4's hook exists for, and the failure is silent in the
deploy log: no hook ran, so no hook failed.

> **The deploy command carries a `--timeout`, and the number is owed to §13.6
> rather than chosen here.** Helm blocks on a hook whatever `--wait` says, so
> the migration Job gets whatever `--timeout` allows and the default is five
> minutes. §13.6's `MigrationJobFailed` pages on a Job unfinished past 900
> seconds, plus `for: 1m` — sixteen minutes — so at the default Helm gives up
> first and a Job that succeeds after it is a finished one with nothing having
> fired: a failed release and no alert. `deploy/helm/README.md`
> sets `--timeout 20m` on both documented commands, and **20m > 16m is the
> constraint**; move either number and the other follows.

The migrator's image is `src/Services/<Service>/<Service>.Migrator/Dockerfile`.
It restores and publishes on the API image's terms, with no `Common.Web` line
— the migrator's reference chain stops at Infrastructure — and differs in its
final stage:

```dockerfile
# Runtime, not aspnet — the migrator has no listener. -extra, because plain
# chiseled runs globalization-invariant and Microsoft.Data.SqlClient refuses
# it; ICU and tzdata are the whole difference.
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled-extra@sha256:<digest> AS final
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "<Service>.Migrator.dll"]
```

§15.1's `images` job, in `.github/workflows/ci.yml`, builds both from one
matrix and under one tag:

```yaml
strategy:
  matrix:
    include:
      - filter: <service>
        image: <service>-api
        dockerfile: src/Services/<Service>/<Service>.Api/Dockerfile
      - filter: <service>
        image: <service>-migrator
        dockerfile: src/Services/<Service>/<Service>.Migrator/Dockerfile
steps:
  - name: Build ${{ matrix.image }}
    if: ${{ needs.changes.outputs[matrix.filter] == 'true' }}
    run: >
      bash .github/pipeline-gate/image_retry.sh run "Build"
      docker build
      --file ${{ matrix.dockerfile }}
      --tag ${{ matrix.image }}:${{ github.sha }}
      --tag "$REGISTRY/${{ matrix.image }}:${{ github.sha }}"
      --label org.opencontainers.image.source=https://github.com/${{ github.repository }}
      --label org.opencontainers.image.revision=${{ github.sha }}
      --build-arg SET_VERSION=${{ needs.changes.outputs.set-version }}
      .
```

Both images carry the **same tag**, which is what lets `values.yaml` hold one
`image.tag` and the Helm hook interpolate it into the migrator reference
(§7.4). A migrator built from a different commit than the API it precedes is
the exact failure the migration hook exists to prevent.

**What is built is inventoried, and what is pushed is signed.** On `main` the
`publish-images` job takes that matrix and builds that line
([ADR-197](adr/ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)),
pushes each image to GHCR as `$REGISTRY/<image>:<sha>`, `REGISTRY` being the
one workflow-level value in `ci.yml` that owns the address, reads the digest
back, and by that digest signs it keyless, attests its provenance and attests
its SBOM. The rollout verifies the signature and the provenance before its first
Helm command
([ADR-109](adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md),
[ADR-071](adr/ADR-071-every-image-carries-an-sbom-and-signing-waits-on-a-registry.md)),
and holds both to the commit the tag names and the provenance to the image it
asked for
([ADR-404](adr/ADR-404-the-rollout-holds-an-image-to-the-commit-its-tag-names-3099-amending-adr-109-and-adr-201.md)).
The job is path-filtered, so a dispatch of `ci.yml` builds and signs every image
once, but for the alert rules', whose version only a push gives
([ADR-279](adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).
**Each image has a moving `main` tag.** A leg that signs an image also moves
`$REGISTRY/<image>:main` to that digest, after the attestations and only
forward, and a leg that built nothing leaves it alone, so the tag names the
newest signed build but for the crossed runs and the failed run that ADR names,
and the set of `:main` tags is a full, current set for a consumer
([ADR-134](adr/ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)).
**A verified digest is what a release will pull.** Every chart takes
`image.digest` and `image.migratorDigest` and pins the reference to them when
they are set; the rollout passes the digest `cosign verify` reported, and
`image.registry` from `REGISTRY`
([ADR-081](adr/ADR-081-a-workload-image-may-be-pinned-by-digest-and-the-rollout-pins-it-once-a-registry-exists.md)).
GHCR has no tag immutability: this pinning is what answers a tag overwritten
after the rollout verified it, and the checks above are what answer one
overwritten before.
**What ADR-199 does not keep is pruned, once opted in.** A run on a
schedule, or after `CI` ends a push on `main`
([ADR-432](adr/ADR-432-the-prune-also-starts-when-ci-ends-on-main-and-stands-down-for-the-hours-requests-3233.md)),
deletes the container versions outside what
[ADR-199](adr/ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)
keeps, walking the manifests so that an image's untagged children, signature
and attestations go only after it. Its packages are the image matrix's
([ADR-200](adr/ADR-200-the-prune-takes-its-packages-from-the-image-matrix-1915-amending-adr-199.md)),
and the compose layer cache, of which only untagged versions go
([ADR-307](adr/ADR-307-the-compose-layer-cache-is-pruned-of-its-untagged-versions-2638-amending-adr-199-and-adr-200.md)),
a conformance image has a longer window than the rest
([ADR-371](adr/ADR-371-a-conformance-image-outlasts-the-prunes-window-so-a-digest-a-consumer-pins-stays-2883-amending-adr-199-and-adr-259.md)),
and the rollout tags each digest it verified before Helm pins it, so a rebuilt
commit tag does not leave the digest of a release `deploy.yml` makes to the
prune
([ADR-201](adr/ADR-201-the-rollout-tags-the-digest-it-verified-so-the-prune-keeps-what-a-release-pins-1915-amending-adr-109-and-adr-199.md)).
A run's cap is shared among the packages
([ADR-391](adr/ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md)),
and a deleting run that leaves more than the next can delete fails where its
backlog has grown
([ADR-414](adr/ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md)).

## 15.3 Deployment

Each service gets a Helm chart; an umbrella chart deploys the platform.

**A deployable is described once**, by its descriptor under
`deploy/canary/deployables/`, and these readers take the list from there:
the rollout's dispatch through `canary.py chart`, `realm.yml`'s scheduled job
through `canary.py workloads`, the canary's plan, and `deploy/helm/smoke.sh`'s
cases. None of those lists a deployable, and neither does this chapter;
[`deploy/canary/README.md`](../../deploy/canary/README.md) owns the schema.
CI's path filters and image matrix are a list kept separately, in `ci.yml`,
which [`.github/pipeline-gate/`](../../.github/pipeline-gate/README.md) holds
to the Dockerfiles; so is the library chart's capability map, in
`commerce.env` and the parts it calls
([ADR-451](adr/ADR-451-the-library-chart-keeps-a-services-part-in-a-file-of-its-own-3032-amending-adr-447.md)), which
`smoke.sh` holds to each descriptor's
`smoke.capabilities`.

> **One release owns a RESOURCE, and that is what the two install modes
> cannot share.** Helm stamps `meta.helm.sh/release-name` onto everything it
> creates, and these charts render fixed names — the Service name is routing
> configuration and cannot carry a release prefix. So the umbrella and a
> per-service release cannot both own `catalog-api`: whichever installs second
> is rejected for ownership, in either order.
>
> **Not "one release per namespace", which would contradict the model
> immediately below.** Production is several per-service releases sharing one
> namespace, and that is fine — they own disjoint sets of objects. The conflict
> is overlap, not co-tenancy. **§15.1 settles which one production
> uses**: its config-only deploy reads `helm get values ordering-api`, a
> per-service release by name, because the pipeline builds and deploys per
> service. The
> umbrella's job is standing an environment up *whole* — a fresh cluster, a
> review environment — where one command is the point and nothing deploys
> independently afterwards. Nothing in a render can catch a mix; the conflict
> is an API-server error at install time.

**The charts deploy this platform's workloads and no store.** Each service's
database and the BFF's, both Redis instances, the broker, Keycloak's database,
the log and trace stores and the product-image object store
([ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)) are run by the deployment, outside this
repository, and the deployment owes each a stated recovery point and recovery
time, a role that runs its restore, and a rehearsal of that restore. What each
store's loss costs differs enough that the demand differs too — a service's
database is the store of record, and a Redis instance is replaced empty and
never restored — and the record states it per store, along with what the
broker's queues are declared as and why.

> **Decision — every store is run outside this repository, to a stated
> recovery point.** See
> [ADR-064](adr/ADR-064-every-store-is-run-outside-this-repository-to-a-stated-recovery-point.md).

**Every workload is fenced, both ways, on both tracks.** The library chart
renders a default-deny `NetworkPolicy` for each release's own pods, and each
chart's `networkPolicy` values name the edges it is allowed: the in-namespace
peers by workload name and port name, and everything outside the namespace —
the identity provider, the stores, a carrier, a relay, a payment provider — as
peers the deployment states. A capability that is on with no peer stated
refuses to render, and so does a peer wider than a /8, or a selector that
names neither a namespace nor a pod
([ADR-080](adr/ADR-080-a-networkpolicy-peer-is-refused-wider-than-a-8-or-with-selectors-that-name-nothing.md)).
DNS and the OTLP
endpoint carry defaults that name one place each, for the reason ADR-065
gives.
**It is enforced only where the cluster's network plugin enforces it**, and a
hostname cannot be a peer in the core API, so a third party is named by the
address ranges it publishes, or by a plugin's own hostname policy layered on
top. The migration Job's pods are fenced by a hook policy of their own,
rendered ahead of the Job, for the reason ADR-069 gives.
`deploy/helm/smoke.sh` holds every chart to rendering one, the egress to
the capabilities its values enable, both ends of every in-namespace edge to
each other, the canary's rules to the stable track's, and every migration
Job's pods to a policy that exists before them.

> **Decision — every workload is fenced by a default-deny NetworkPolicy.** See
> [ADR-065](adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md),
> which holds the table of who may reach whom, and
> [ADR-069](adr/ADR-069-the-migration-job-is-fenced-by-a-hook-policy-of-its-own.md),
> which fences the migration Job.

**Every pod meets Pod Security "restricted".** Both pod templates run as
non-root under the `RuntimeDefault` seccomp profile, with no privilege
escalation, no capabilities and a read-only root filesystem, and an `emptyDir`
at `/tmp` is the one writable path. The namespace's enforcement label is the
installer's to set.

> **Decision — every pod meets Pod Security "restricted", with a read-only
> root filesystem.** See
> [ADR-082](adr/ADR-082-every-pod-meets-pod-security-restricted-with-a-read-only-root-filesystem.md).

**The templates live once, in a library chart.** `deploy/helm/common` is a
`type: library` chart every **deployable** chart takes as a `file://`
dependency, and each one's templates are one-line includes of it, but for one
that chart alone needs, as the gateway's below. The umbrella
is the exception and takes no such dependency: it depends on the deployable
charts, and reaches the library only through them — which is why they have to
be resolved first, or it packages a subchart whose templates are missing.

That is the same decision §4.5's scaffold takes for the solution — in the
reference domain Catalog is read at run time ([E.2.8](appendix-e-reference-domain.md#e28-the-scaffold-template)) so there is one copy
of the wiring rather than two that drift — arrived at from the other side:
without it, every deployable carries its own copy of the probe block, and fixing
a probe means finding all of them. What differs per deployable is its values
file, and that is what the fences below show.

**No count in that sentence, deliberately**: a number describing this tree is
wrong on the change that adds a deployable chart, and the rule is not.

**The fences below are excerpts of the file the sentence before each names.**
A fence that names a path and then disagrees with the file at that path is the
drift the one rule exists to close — a later edit to either side has nothing to
grep against. So each is the file's own lines, those the surrounding argument
turns on, and the file holds the rest; the files themselves are the one
`values.yaml` per deployable chart, and `deploy/helm/smoke.sh` is what holds
them to the claims made here. `platform/values.yaml` is the one file in that
tree that is deliberately not one of them — it holds `{}`, and says why a value
there would silently win over the subchart that owns it.

The cost is one command: `file://` dependencies resolve from disk, but they
must be resolved before `helm lint` or `helm template` will run. `charts/` and
`Chart.lock` are generated and ignored, not committed, as
`.gitignore` argues.

> **The workload's name is routing configuration, not a Helm convention.**
> Helm's `fullname` is `{{ .Release.Name }}-{{ .Chart.Name }}`, and that is
> wrong here: §10.2's route file resolves `http://catalog-api:8080/`,
> [§9.7](09-messaging.md)'s pricing hop `http://catalog-api:8081` and
> [E.6.13](appendix-e-reference-domain.md#e613-the-device-registration)'s hop `http://notifications-api:8081`,
> all as literals in source, on the stated grounds that the host *is* the
> Kubernetes Service name. A release-derived name makes that false the moment
> the umbrella installs the same workload under its own release name, and the
> failure is a 502 rather than a template error. So every chart carries a
> required `workload.name`, the Service takes it verbatim, and the selector
> carries it and nothing release-scoped — because a selector is **workload
> identity** rather than release bookkeeping. These pods are found by the same
> name their callers dial, and a Deployment never lets that field change
> afterwards.

A service's chart is `deploy/helm/<service>/values.yaml`, shown here for a
service that has a database, a broker and Redis and calls no peer
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names the service whose file it is):

```yaml
workload:
  name: <service>-api

replicaCount: 3

image:
  registry: registry.example.com/commerce
  api: <service>-api
  migrator: <service>-migrator
  tag: ""

resources:
  requests: { cpu: 100m, memory: 256Mi }
  limits:   { memory: 512Mi }          # No CPU limit — §15.3.

autoscaling:
  enabled: true
  minReplicas: 3
  maxReplicas: 20
  targetCPUUtilizationPercentage: 70

podDisruptionBudget:
  enabled: true
  minAvailable: 2

# Spread across nodes as a rule and across zones as a preference (§15.3).
topologySpread:
  maxSkew: 1
  whenUnsatisfiable:
    node: DoNotSchedule
    zone: ScheduleAnyway

terminationGracePeriodSeconds: 45

probes:
  probePort: http
  liveness:  { path: /health/live,  initialDelaySeconds: 10, periodSeconds: 10 }
  readiness: { path: /health/ready, initialDelaySeconds: 5,  periodSeconds: 5 }
  startup:   { path: /health/startup, failureThreshold: 30,  periodSeconds: 2 }

service:
  # True: the gateway dials this workload by name. False is the worker case
  # (§15.3): of the two routing keys, the one a worker's chart sets
  # differently.
  enabled: true

ingress:
  # False, and written down rather than omitted (§15.3). A service is reached
  # through the gateway (§10.2); an Ingress here would be a second door past
  # the edge's rate limiting, CORS policy and forwarded-header handling.
  enabled: false

identity:
  authority: https://id.example.com/realms/commerce
  # False, and written down rather than absent: §15.4's
  # required-for-some-hosts category is a claim a chart has to make, not one to
  # infer from a missing key.
  clientCredentials: false

database:
  enabled: true
  # GetConnectionString("<Service>") at runtime, "<Service>Migrator" in the hook.
  connectionName: <Service>
  runtimeSecretRef:
    name: <service>-database
    key: connection-string
  migratorSecretRef:
    name: <service>-migrator-secret
    key: connection-string

broker:
  enabled: true
  secretRef:
    name: <service>-rabbitmq
    key: connection-string

redis:
  enabled: true
  secretRef:
    name: <service>-redis
    cacheKey: cache-connection-string
    coordinationKey: coordination-connection-string

observability:
  otlpEndpoint: http://otel-collector.observability:4317
  serviceName: <Service>.Api   # the host's own service.name; required (ADR-224)
```

`image.registry` is the registry namespace only: each workload appends its
own name, so the chart can reference both the API and the migrator (§7.4) from
one tag. That tag is supplied by CI and never `latest`, and it is empty rather
than defaulted, because a deploy that cannot name its tag must fail rather than
roll something; a config-only deploy reads the running value back (§15.1).
The default is a placeholder: the rollout overrides it with `ci.yml`'s
`REGISTRY`, so the address has the one owner §15.2 names and no chart carries
a second copy of it. Every probe addresses the container port named `http`, and
not the `grpc` one: the health endpoints are mapped on the REST surface, and an
HTTP/2-only endpoint answers an HTTP/1.1 probe with a 400, which reads as a dead
pod. `terminationGracePeriodSeconds` must exceed the host's own shutdown
timeout, and the number is measured at the end of this section rather than
chosen.

`identity` holds the authority, to validate incoming JWTs (§11.2), and nothing
else. `Identity:Client` is what a host presents when it *calls* a peer (§11.5),
and this service calls none: what it needs of a peer's data comes from a local
projection (§6.4) and the rest goes over the broker. `clientCredentials: false`
is what declares that — no Keycloak client, no secret in the vault and nothing
to rotate.
`database.connectionName` is the .NET configuration key and not the database
name, and the migrator's key is that one plus §7.1's suffix. Two identities
are two Secrets: the runtime login has DML only, and the migrator login is
mounted into the hook Job and nowhere else. Each `redis` and `broker` Secret
is this service's own, never another's, because each connection string
carries the service's own account (§8.1,
[ADR-036](adr/ADR-036-the-broker-has-a-per-service-identity.md)).

**The Kind column of §15.4 is the template, read down.** Everything it marks
Config is rendered into a ConfigMap the pod mounts with `envFrom`; everything
it marks Secret is an `env` entry with a `secretKeyRef`. The charts
**reference** Secrets and never create them — External Secrets Operator owns
the objects (§15.4), and a chart that templated a connection string would put a
password into `helm get values` and into every diff of the repository.

**The pod template hashes the chart's values, so a config-only deploy actually
rolls.** Changing a ConfigMap changes nothing a running pod reads — the
environment was bound at start — so without an annotation that moves with the
values, `helm upgrade` reports success and every pod carries on serving what it
started with. The hash covers three things — **the whole of `.Values`**, less
the values rendered into a file a running pod follows
([ADR-113](adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md),
[ADR-119](adr/ADR-119-an-operator-switches-a-gateway-route-from-a-file-that-reloads-and-the-gateway-chart-renders-it-1022.md),
[ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)),
and less `replicaCount`, since a count changes no pod and a rung of §15.5's
ladder would otherwise replace the canary pods the one before it judged,
the ConfigMap the common template renders, and the body of every entry a chart
declares in `extraConfigMaps` — and the last two are there because values
alone miss what the *templates* do. Hashing `.Values` covers what the operator
changes; hashing the renders covers what a chart bump changes with no values
edit at all — a key added or renamed in `commerce.config`, or an edit to the
gateway's own edge-config template, either of which rewrites a mounted object
while the pod template stays byte-identical. The cost of the wider hash is a
rollout on a key the container never sees, such as `autoscaling.maxReplicas`,
and that is the safe direction.

> **That hash covers values, and a rotated Secret is not one — this is owed.**
> Kubernetes snapshots a `secretKeyRef` into the container's environment when
> the container **starts**, and External Secrets rotating the underlying Secret
> changes nothing about a running pod. The chart's values are identical across
> that rotation, so the checksum is identical, so nothing rolls: every service
> keeps its previous database, broker and client credentials until some
> unrelated deploy restarts it — and revoking the old credential then takes the
> platform down at a moment nobody connected to a deploy.
>
> The interim procedure is explicit and manual: **a rotation is not complete
> until the consuming workloads have been restarted**, before the old
> credential is revoked. Closing it properly is a platform decision this
> chapter has not taken — a reload controller watching the Secret, versioned
> Secret names that change the pod spec, or projected-token-style remounting —
> and it belongs with the operational secrets work
> [`docs/secrets.md`](../secrets.md) owns rather than being chosen here by a
> chart.

**`replicas` is omitted from the Deployment whenever the HPA is enabled**,
which is not the same as setting it to `minReplicas`. It is a managed field:
present, every `helm upgrade` writes the chart's value and the autoscaler
writes it back — so a config-only deploy (§15.1) scales the service down and it
climbs out again over the following minutes, with nothing in the deploy log
saying so.

**A service an operator may switch off is switched off by `suspended: true`,
not by `kubectl scale`**, which the next deploy undoes, and an HPA at once. The
Deployment then renders `replicas: 0`, the HPA and the PodDisruptionBudget are
not rendered, and the migration Job still is, so the schema keeps up with its
release. Which
charts may take the value is
[ADR-104](adr/ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)'s
table: a chart whose `suspendable` is not true refuses it, `smoke.sh` holds that
value to the table and renders every chart suspended, and a canary refuses it.
The queue-backlog rule (§13.6) is kept, not silenced: it is a ticket and not a
page, so a suspension does not page, and a suspended consumer's queue may or
may not reach it. `QueueWithoutConsumer` (§13.6) leaves a suspended release out.
Neither is a measure of the ADR's bound, which the operator reads from the ADR.

**Every Deployment spreads its replicas across nodes as a rule and across
zones as a preference**, because a disruption budget covers voluntary
evictions only: without a spread, every replica on one node is a legal
schedule, and that node's loss takes the workload to zero. The two halves
differ on purpose. Across nodes the constraint is `DoNotSchedule`, so a
replica that cannot be placed evenly waits as a pending pod and a rollout
stops where anyone can see it; the cost is that on a small cluster one full
node can hold a rollout or a scale-out until it frees, which is why the
choice is a value. A node whose taints the pods do not tolerate is no domain
at all (`nodeTaintsPolicy: Honor`), or an empty control-plane node would hold
every other node to one replica for good. Across zones it is
`ScheduleAnyway`, because the hard form excludes every node with no zone
label, and a cluster that labels no zones would schedule nothing. Each
constraint counts only its own track and, through `matchLabelKeys`, only its
own revision, so neither a canary rung nor a rolling update's surge is held
back by where the other pods sit. The skew and both choices are values, and
the library chart refuses a policy the API server would refuse only after the
upgrade had begun.

**A key joins a chart when a host's code reads it, and not before**, with the
two standing exceptions below and any a record names for a key of its own. That
is §14.1's rule for Compose blocks — an environment variable nothing reads is
the container form of an unused registration — and it is why a chart carries the
two Redis connection strings only when its host calls `AddRedisConnections`.

**The charts whose host calls it carry them**, because §8.5's
`IdempotencyBehavior` claims a `{service}:idem:` key before any protected
command runs, so each of those charts carries a `redis:` block on `broker`'s
shape — one Secret, but two distinct keys where the broker needs one — and
§15.4's column is unconditional for them. Every other chart declares
`redis.enabled: false` — written down rather than omitted, because a
capability is a claim a chart makes rather than one to infer from a missing
key.

Which charts those are is not listed here. `deploy/helm/smoke.sh` reads each
deployable's source, named by its descriptor, for a call to
`AddRedisConnections` and asserts that chart declares `redis` — in **both**
directions, so a chart that stops calling it and keeps the block fails too.

**Both keys are required together even though only the coordination one is
read**, and the reason is the code's rather than the chart's:
`AddRedisConnections` is one call by design (§8.2) and reads both eagerly, so a
chart supplying one renders cleanly and produces a pod that will not start.
`deploy/helm/smoke.sh` asserts the two `secretKeyRef` keys **differ** as well as
being present — one key copied onto both rows passes every count and points
§8.5's claims at the `allkeys-lru` instance §8.1 exists to keep them off.

**No chart carries a seed key, and that is a statement rather than an
omission.** [§14.3](14-local-development.md) gates development seeding on an
explicit `Seed:Enabled` flag *and* a Development environment name, and this
chart supplies neither: the migration Job renders exactly one `env` entry —
the migrator connection string of §7.1 — and no template here sets an
environment name for any workload, so every deployed migrator runs as
`Production`. Turning seeding on in a deployment would therefore take a new entry
in the library chart's Job template as well as a `seed.enabled: true` in a
values file, both of them lines somebody reviews. That is the first exception
to this section's rule that a key joins a chart when a host's code reads it:
`CatalogSeeder` and `InventorySeeder` sit behind a gate that reads the flag,
and the workload running with DDL rights is where the key stays out, which
`deploy/helm/smoke.sh` asserts of every render. A migrator's `Republish` flag
stays out on the same terms: an operator sets it on a Job of its own, started by
hand, and never on the hook's
([ADR-090](adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)).

**A key with a default in code may stay out of the charts until a deployment
needs another value**, and that is the second exception
([ADR-343](adr/ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)).
The host runs on the default, and a chart value repeating it would be a second
owner of it. The change that first needs another value adds the key to the
chart. The levers of
[ADR-128](adr/ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md)
and
[ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)
are the part no chart gains: a Compose override alone sets them. A key only the
deployment can answer, such as an address, a credential or a jurisdiction's
table, is no part of the exception, even where the host starts without it: until
a chart renders one, the record that adds it names an exception of its own.

**A worker gets a service chart with no Service and no Ingress.** It consumes
from the broker and exposes no API, so its only listener is the health
endpoint §13.5 requires — which is a reason to keep
Kestrel bound and no reason at all to route to it. The probes address the pod
directly, because kubelet reaches a container port without a Service in front
of it, and telemetry is pushed to the collector rather than scraped (§13.2), so
nothing else needs a stable name for these pods either. A worker's
`deploy/helm/<service>/values.yaml` writes both routing keys down
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names the reference domain's workers), and of the two only the first differs
from a service's:

```yaml
service:
  # False, and the key §15.3's callout is about: a worker's safety comes from
  # having no route, so the absence of a route is the thing to assert.
  enabled: false

ingress:
  # False, and refused with the Service off anyway (_ingress.tpl): an Ingress
  # whose backend does not exist installs cleanly and answers 503.
  enabled: false
```

**Of these two routing keys, a worker's chart differs from a service's in
one.** Only the gateway has `ingress.enabled: true`: every service with
a public API and the BFF are reached *through* the edge (§10.1, §10.2), so an
Ingress on any of them would publish a second door past the rate limiting, the
CORS policy and the forwarded-header handling that live there. A second host
that serves the BFF alone is reached through the BFF, behind that same edge, and
has no route at all
([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)).
Against a service, a worker differs by `service.enabled` alone **among these
two keys**, which is what this paragraph is about; a worker's chart differs in
more than them, and the next paragraph says how.

**A worker's replica count is a decision and not a copy.** CPU utilisation is
the wrong signal for a host that waits on a queue and on a third party — it
idles through a carrier's or a relay's outage and through a backlog alike —
so each worker's chart sets `autoscaling.enabled: false` and a
`replicaCount` of its own, for availability across a node drain. **What says
that count is too few is the worker's own overdue gauge**, not the queue: §13.6's
queue-backlog rule watches each service's receive endpoint, and each one's
consumers only write a row, so the replica-bound work is the workers': the
passes that claim the rows. Each gauge is the wait of the rows a pass is due to
claim and has not, and a gauge by the step a row waits on is the dependency's
wait beside it rather than the pass's. In the reference domain, each worker's
gauges, rows and passes are named in
[Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment).
[`queue-backlog.md`](../runbooks/queue-backlog.md) says how to read them.
`deploy/helm/smoke.sh` partitions the charts into the autoscaled and the
fixed-replica, and holds each chart's values to its side, because a branch
driven by the file it is judging asserts nothing.
§15.5's rollout already supports it: the first rung scales the Deployment and
raises an HPA floor only where there is one.

> **Decision — a worker that waits on a third party is scaled by hand.** See
> [ADR-063](adr/ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md).
> For every such worker alike, the backlog procedure is the cue,
> `queue-backlog.md` carries the step, and the ceiling is the carrier's or the
> relay's rate limit rather than the queue's depth.

Both keys are written down rather than left absent, because a key that is
missing looks the same whether it was considered or forgotten.

> The failure to design against is not an attacker finding a worker's `/health`.
> It is a well-meaning `helm` values copy that keeps `ingress.enabled: true`
> because it came from **the gateway's** chart — the one chart that has it, and
> the obvious thing to copy from when a new deployable needs an entry in
> `deploy/helm/` — and publishes a host with no authentication middleware in
> front of it, because a service with no public API never needed any. **A
> worker's safety comes from having no route, so the absence of a route is the
> thing to assert.**

The charts whose host calls out under a grant of its own carry client
credentials and no other chart does, and which charts those are is the design
rather than an oversight
([ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)).
`deploy/helm/web-bff/values.yaml` is one of them:

```yaml
identity:
  authority: https://id.example.com/realms/commerce
  # A switch of its own rather than clientId's presence (§15.3).
  clientCredentials: true
  # ValidateOnStart requires all three (§15.4), since this host calls a peer
  # (§9.7), so a blank one fails the render and not the pod. The secret is a
  # reference, never a value.
  clientId: web-bff
  scope: commerce-api
  clientSecretRef:
    name: web-bff-identity
    key: client-secret
```

The switch is a key of its own because clearing `clientId` is no way to opt out:
the host binds its options whatever the chart says, so the release would render
and its pod would refuse to start. The converse fails the render too: a
`clientId` without the boolean is refused, because without the boolean none of the three values reaches the pod,
and a host that binds `ServiceIdentityOptions` refuses to boot without them.

> **A further chart setting `identity.clientCredentials: true` is a design
> change, not a configuration change.** It means another host started calling
> out under a grant of its own, which ADR-017's budget or ADR-052's reads have
> to argue for — so the review question is not "does the secret exist" but "why
> is this call not an event". ADR-052 is where that question was answered for
> each worker it gives a read, so a review of those charts cites that record
> rather than arguing it again.

**The BFF's chart carries a migrator, as a service's does.** Its projection
is a schema of its own
([ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)),
so its values name `image.migrator`, it renders `templates/migrate-job.yaml`,
and its descriptor says `migrator: true` — the gateway is the chart below
that has none of the three.

The gateway's chart is not a service chart with the database parts deleted. It
has no migrator, no client credentials, and the ingress and CORS keys no
service has — and every one of those differences is something it will not start
without, or will start wrongly without. `deploy/helm/gateway/values.yaml`,
where it differs from a service's:

```yaml
image:
  registry: registry.example.com/commerce
  api: gateway
  # No migrator key: the gateway owns no database (§10.1), so §7.4's
  # migration hook has nothing to run for it. This chart also carries no
  # templates/migrate-job.yaml — §15.3's point that the gateway's chart is not
  # a service chart with the database parts deleted — so the absence is
  # structural and the missing key is the values half of the same statement.
  # smoke.sh asserts the two halves agree, because either one alone is a claim
  # nothing checks.
  tag: ""

resources:
  requests: { cpu: 200m, memory: 128Mi }
  limits:   { memory: 256Mi }

autoscaling:
  enabled: true
  minReplicas: 3
  maxReplicas: 30          # every external request passes through here
  targetCPUUtilizationPercentage: 70

identity:
  # Authority only. The gateway validates JWTs (§11.2) but calls nobody —
  # YARP forwards the caller's token — so there is no clientSecretRef here
  # and no gateway entry in External Secrets (§11.5, §15.4).
  authority: https://id.example.com/realms/commerce
  clientCredentials: false

database:
  enabled: false
broker:
  enabled: false

redis:
  enabled: false

ingress:
  # True in every Kubernetes environment: TLS terminates at the load balancer
  # or Ingress (§10.1), so RemoteIpAddress is the ingress on every request
  # until UseForwardedHeaders runs. The same key is false in §14.1's Compose,
  # where the gateway IS the edge — not an inconsistency to reconcile, but one
  # setting correctly describing two topologies.
  enabled: true
  className: nginx
  host: api.example.com
  tls:
    secretName: gateway-tls
  trustedNetworks: []

cors:
  # Off is complete where the web app alone calls, through the CDN on the same
  # origin, so no preflight arrives. A deployment serving the packaged app
  # turns it on and lists that app's origins (ADR-384).
  enabled: false
  # origins: [ "https://shop.example.com" ]  # mandatory once enabled is true:
  # the chart refuses to render an empty list (§15.4).
  origins: []
  # Response headers a client may read beside the gateway's own two (ADR-393).
  exposedHeaders: []

routes: {}
clusters: {}
routePermissions: []

extraConfigMaps:
  - edge
  - own-routes
```

**The migration hook belongs to each service chart rather than to the
umbrella**, because a subchart's hooks run in the parent's release: so placed,
one deployable can be rolled on its own and still migrate. **A service with two
hosts on one database migrates from one chart alone**, since two hooks over one
schema race: the other host's chart renders no Job and is rolled only at the
revision the migrating release serves, and that release only while the other
host serves that same revision, so the two roll in lockstep. Its descriptor's
`migratedBy` names the pair and the rollout refuses either tag otherwise
([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md),
[ADR-122](adr/ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md)).
`smoke.sh` holds such a chart to a third class, beside the charts that migrate
their own database and those that own none. **A value two releases are each
given is held equal before either rolls**: a descriptor's `sharesValues`
names the pair and the values path, and the rollout refuses either release
while the values it would be installed with differ from the ones the other
runs ([ADR-125](adr/ADR-125-a-value-two-releases-are-each-given-is-held-equal-before-either-rolls-1042.md)).
**A value whose rows an earlier revision misreads stays empty while either
track serves one**: a descriptor's `emptyUntil` names the path and the
revision, and the rollout refuses the release while the path names anything
and either track's revision is older, and refuses a tag older than the
revision while the stable track serves it or later
([ADR-126](adr/ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
[ADR-127](adr/ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)).
**The gateway's probes are a service's three, and its readiness set is empty
on purpose.** It
proxies other services and depends on all of them; what it does not do is
report unready when one is down, which would take the edge out of rotation for
a fault it is meant to pass through. The host declares that at the call site,
with `MapCommonHealthEndpoints(ownsNoReadinessDependencies: true)`, rather
than leaving the empty set to pass on its own (§13.5).

**`ingress.enabled` carries two meanings at once, deliberately**: an Ingress
object exists, *and* the host behind it is behind a proxy — which is what
`Ingress__Enabled` tells the forwarded-headers block. `className` is required,
because an Ingress with no class is picked up by whichever controller claims
the default, which is not a deployment decision to leave to a cluster. `tls`
is required too, and the chart refuses to render without it: TLS terminates
here (§10.1), and three arguments rest on that — the gateway rewrites
`Request.Scheme` from this hop's header, ADR-020's compression decision reads
that scheme, and §9.7's hops use plain `http://` *because* the
encrypted hop ended at this object. An overlay clearing it would render a valid
plaintext Ingress and falsify all three silently.

**`trustedNetworks` is mandatory once the Ingress is enabled, and ships empty**
so the chart refuses to render until an overlay supplies it, as a list of
CIDRs such as `[ "10.42.0.0/16" ]`, set per environment. These are the
ingress controller's pod CIDRs, not the cluster's: anything trusted here can
set `X-Forwarded-For`. A plausible default is worse than none. Too narrow, and
the real ingress is untrusted, its forwarded header ignored, and §10.3's
per-client limit collapses into one global bucket; too broad, and any pod in
the range picks its own rate-limit partition and its own client IP in the
logs. Neither shows up in a render or a rollout, but for the widest case:
[ADR-214](adr/ADR-214-a-trusted-forwarding-network-is-refused-wider-than-a-8-2166-amending-adr-080.md)
refuses an entry wider than a /8, in the chart and in the gateway.

**The gateway's edge ConfigMap is rendered by a template only this chart
has**, `templates/edge-config.yaml`. Its two keys are read by `Gateway.Api` and
by nothing else in the platform, so a shared template carrying them would put
a conditional in every chart to describe one — which is this section's
opening sentence, in YAML. `extraConfigMaps` names a *suffix* rather than a
name: the mount and the ConfigMap's own metadata both derive from
`workload.name`, so a renamed workload cannot mount one ConfigMap while
rendering another.

**Both flags fail the render rather than the pod.** `Ingress__TrustedNetworks`
and `Cors__Origins` are §15.4's *conditionally required* category, and the
host's own guards already refuse an empty one — but `GetRequiredSection` proves
a section exists and nothing more, so the failure arrives at startup naming a
key nobody set. The chart refuses to template instead, and says which chart
value is missing. `helm upgrade` never runs; nothing rolls.

**And blank counts as missing here too**, which an emptiness check does not
see: a list holding `" "` is truthy in a template, so it renders a blank value
and the host throws at startup — after the rollout has begun, which is exactly
what the render-time guard exists to prevent. Each entry is checked, not just
the list.

**A deployment's own routes are values of this chart**, rendered by
`templates/own-routes.yaml` into a ConfigMap of their own: the routes, the
clusters they forward to, and the permissions that guard them (§10.2).

```yaml
routes:
  partner:
    cluster: partner
    path: /api/v1/partner/{**catch-all}
    methods: [GET]                     # left out, every method matches
    authorizationPolicy: partner:read
    rateLimiterPolicy: authenticated
    pathRemovePrefix: /api             # left out, nothing is stripped
clusters:
  partner:
    address: http://partner-api.partner:8080/
    healthPath: /health/ready
routePermissions: [partner:read]
networkPolicy:
  clusters:
    partner:
      to:
        - namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: partner } }
```

They add to the platform's routes and change none, so an id the platform uses
is refused, and a cluster with no peer stated fails the render as any
other destination does
([ADR-280](adr/ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)).

**Two more pairs cannot be set independently, and the chart says so.** An
Ingress needs `service.enabled`, because its backend *is* this workload's
Service — without one the release installs cleanly and the controller answers
503 for every request. And an Ingress needs `tls`, for the reason given above.
Both are the shape of a values file copied from a chart that meant something
different, which is the failure §15.3 opens by naming.

`ingress.enabled: true` in Kubernetes and `Ingress__Enabled: "false"` in Compose
([§14.1](14-local-development.md)) are not an inconsistency to reconcile — they are the same setting
correctly describing two different topologies, which is why it is a value and
not a constant.

Setting a **memory limit but no CPU limit** is deliberate. Memory is
incompressible — a leak must be bounded or it takes down the node. CPU is
compressible, and a CPU limit causes throttling that manifests as unexplained
p99 latency spikes well before the pod is actually short of capacity. Requests
still guarantee the scheduler reserves what the service needs.

`terminationGracePeriodSeconds` must exceed the longest in-flight operation, and
the application must handle `SIGTERM` by draining: stop accepting new work,
finish what is in progress, then exit. ASP.NET Core does this for HTTP requests
automatically; message consumers need `StopAsync` to be given time to finish the
current message.

**The longest in-flight operation is the framework's own ceiling, not a
per-service estimate, and that is what fixes each chart's
`terminationGracePeriodSeconds` at 45.**
`HostOptions.ShutdownTimeout` is what bounds the drain — the host waits up to
that long for every hosted service to stop and then exits regardless — and its
default is **30 seconds**, measured on the pinned SDK rather than read off a
documentation page, with nothing in this solution overriding it.
Every request deadline sits inside that window —
`ServiceOptions.OperationTimeout` and the gateway's longer
`GatewayLimits.RequestTimeout` alike
([ADR-066](adr/ADR-066-a-request-past-its-hosts-deadline-is-answered-504.md)) —
so the ceiling subsumes them. Kubernetes' own default grace period is also 30,
which is the trap: **30 is not a margin over 30.** A pod left at the default is
`SIGKILL`ed at the instant the host would have finished draining, and the
symptom is a request or a message lost on every rolling deploy — attributed to
anything but the deploy, because nothing logs it.

## 15.4 Configuration and secrets

Every key a service requires, and where each comes from. **This table is the
inventory `ValidateOnStart` enforces** — a `[Required]` option missing from it
is a service that will not boot.

**`docs/secrets.md` is the operational half of this section**, on the terms
`docs/testing.md` holds for [§12](12-test-strategy.md): how a secret travels
from a vault into a pod, how each kind is rotated, and what the places are
that a new required key has to reach. It carries the procedure and **not** the
inventory — the table below is the inventory, and a second copy would be a
second thing to reconcile. Where the two disagree, this section wins.

**Conditionally required is a real category, and it is not the same as
optional.** `Cors__Origins` is not needed when `Cors__Enabled` is false and is
mandatory when it is true — enabling a feature without configuring it is a
silent defect, while leaving it off is a valid topology. Writing such a key as
"optional with a fallback" collapses those two states into one:
`WithOrigins([])` rejects every browser request from a host that starts
cleanly.

**Required-for-some-hosts is a third category, and the mistake it invites runs
the other way.** `Identity__Client__*` is mandatory for a host that makes a
synchronous call under a grant of its own and meaningless for one that does
not — which in this blueprint is **every host but the BFF and the workers
[ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
gives a read, and the one
[ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)
gives an ERP's imports, where its deployment names an ERP**.
The gateway forwards the caller's token rather than minting
its own; every other service exchanges events over the broker and reads local
projections ([§6.4](06-cqrs.md), ADR-002). One set of credentials per such
host, and the number is the point: it is the number of hosts that couple
synchronously under a grant, and it moves only by a decision that says what
each new one reads when it is stolen. The hops that forward the caller's own
token hold no secret, so it does not count them, and
[§11.5](11-identity-authorization.md) names them. Supplying the rest "for
consistency" is not harmless padding — it provisions a Keycloak client, a secret
in the vault and a mount, all of which must be rotated and audited, for
credentials no code path ever sends. Over-supply has no failing test to catch
it, which is why it survives longer than under-supply does.

**`OTEL_EXPORTER_OTLP_ENDPOINT` is required, and the SDK's default is the
reason, not the exemption**: unset, `UseOtlpExporter` exports to
`localhost:4317`, where nothing listens in a pod — so the failure is a host
that starts clean, reports healthy and emits its telemetry into the loopback
interface for as long as nobody looks at a dashboard. That is the same shape
as `WithOrigins([])` two paragraphs up, and the same shape the Ingress and CORS
flags fail the render for. A default that turns a missing value into silence
is worse than one that turns it into a refusal, which is why the column says
required, the chart refuses to render without it, and the default is recorded
here instead.

**The two Redis rows are a fourth category: required exactly when the host
calls `AddRedisConnections`.** Marked required outright, they would have a
chart mount two Secrets for a host that never reads them, and a `secretKeyRef`
to a Secret nobody created is a pod that never starts. That is worse than the
over-supply two paragraphs up, which merely provisions credentials nothing
sends: this one stops the service. The rule is §14.1's, applied one deployment
target over — **a key joins when a host's code reads it**.

`IdempotencyBehavior` reads one, so a chart whose service calls
`AddRedisConnections` carries both rows unconditionally and every other chart
carries neither; this table does not repeat which are which. **Both, not just
the coordination one that is actually read**: `AddRedisConnections` is a
single call by design (§8.2) and reads both eagerly, so a host given one key
throws naming the other. The condition is per chart rather than per platform,
and `deploy/helm/smoke.sh` derives it from `src/` rather than from this table —
a chart whose service calls `AddRedisConnections` must declare `redis`.

The rule for the Kind column is mechanical: **if the value contains a
credential, it is a Secret.** Every connection string here does — SQL Server
carries a login, and RabbitMQ and Redis each carry a **per-service** account —
the broker's from [ADR-036](adr/ADR-036-the-broker-has-a-per-service-identity.md),
Redis's from [§8.1](08-caching-redis.md).
A connection string in a ConfigMap is a password readable by anyone with
namespace read access.

> **The Kind buys RBAC, and it does not buy encryption.** A Secret is a
> *separate resource*, so `get configmaps` and `get secrets` are separate verbs
> and the usual read-only role grants only the first — that separation is the
> whole reason the column exists. What it does **not** do is encrypt anything:
> a Secret's value is base64, which is an encoding, and Kubernetes stores it in
> etcd unencrypted unless an `EncryptionConfiguration` is enabled on the API
> server. **Encryption at rest is a cluster setting this platform depends on
> and does not configure**, and stating it as a property of the Kind is how a
> team ends up believing it is already on. See [`docs/secrets.md`](../secrets.md),
> which carries the operational half of this section.

| Key | Kind | Source | Required |
|---|---|---|---|
| `ConnectionStrings__Ordering` | Secret | External Secrets → runtime identity (§7.1) | ✓ |
| `ConnectionStrings__OrderingMigrator` | Secret | External Secrets → migrator Job only | ✓ (Job) |
| `ConnectionStrings__RedisCache` | **Secret** | External Secrets — carries the service's own §8.1 ACL user and password, from a Secret named per service (`catalog-redis`, `ordering-redis`) and never shared | ✓ **when the host calls `AddRedisConnections`** — see above |
| `ConnectionStrings__RedisCoordination` | **Secret** | External Secrets — separate ACL user, `noeviction` instance | ✓ **when the host calls `AddRedisConnections`** — both or neither |
| `ConnectionStrings__RabbitMq` | Secret | External Secrets — carries the per-service broker account of [ADR-036](adr/ADR-036-the-broker-has-a-per-service-identity.md) | ✓ — the Secret is named per account (`catalog-rabbitmq`, `ordering-rabbitmq`, `web-bff-rabbitmq`) and never shared |
| `Transport__Plaintext__0…n` | Config | Helm `transport.plaintext` → ConfigMap, empty or absent in every chart — a deployer's deliberate setting; the migration Job takes none | ✗ — names each connection [ADR-079](adr/ADR-079-outside-development-an-infrastructure-connection-is-encrypted-unless-the-deployer-names-it-plaintext.md) lets run in plaintext outside Development; for a connection not named, the host refuses to start on a broker string that is not `amqps://`, a Redis string without `ssl=true` or a SQL string that downgrades `Encrypt` or trusts any certificate |
| `Identity__Authority` | Config | Helm `identity.authority` → ConfigMap | ✓ — **every host**, including the gateway |
| `Identity__Client__ClientId` | Config | Helm `identity.clientId` | ✓ **for a host that calls out under a grant of its own** — the BFF ([§9.7](09-messaging.md), [§11.5](11-identity-authorization.md)), each worker [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md) gives a read, and the host [ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md) gives an ERP's imports, where its deployment names an ERP |
| `Identity__Client__Scope` | Config | Helm `identity.scope` | ✓ **for a host that calls out under a grant of its own**, as above |
| `Identity__Client__ClientSecret` | Secret | `web-bff-identity`, `shipping-identity`, `notifications-identity` and, where the deployment names an ERP, `exchange-identity`; one per host, never shared — two hosts on one grant is one host able to act as the other (§11.5). The BFF's two releases are one host and read `web-bff-identity` both ([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)) | ✓ **for a host that calls out under a grant of its own**, as above |
| `Assistant__Provider` | Config | Helm `assistant.provider` → ConfigMap — **`web-bff-assistant` only**; the capability is refused on every other chart, so the main `web-bff` release leaves it unset ([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)) | ✓ **when `assistant.enabled`** — the chart refuses to render it unset and accepts `anthropic` alone; on any other release the host reads it unset as `off`, which builds no provider (`AssistantOptions.ProviderInEffect`) |
| `Assistant__Only` | Config | Rendered `"true"` by the library chart beside `Assistant__Provider`, so on `web-bff-assistant` alone | ✗ — unset is false, every route served; true serves the health and assistant routes alone and registers neither the bus nor the upload store, so that release mounts no broker account and no store pair ([ADR-223](adr/ADR-223-the-assistants-release-runs-under-assistantonly-holding-no-broker-account-and-no-store-pair-2166-item-14.md)) |
| `ANTHROPIC_API_KEY` | Secret | External Secrets → `web-bff-assistant-provider`, named by `assistant.apiKeySecretRef` and read by that release alone. The SDK's own variable, because the host's `Assistant` section refuses a key named like a secret ([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)) | ✓ **when `Assistant__Provider` is `anthropic`** — the chart refuses to render without the reference, and the pod does not start until External Secrets has created the Secret; a key the provider refuses is answered `no-credential` on the status route |
| `ANTHROPIC_BASE_URL` | Config | Helm `assistant.baseUrl` → ConfigMap — **`web-bff-assistant` only** | ✓ **when `assistant.enabled`** — the provider's address, which the SDK reads and the network policy opens; the chart refuses to render without it ([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)) |
| `Cors__Enabled` | Config | Helm `cors.enabled` → ConfigMap — **gateway only** | ✓ |
| `Cors__Origins__0…n` | Config | Helm `cors.origins` → ConfigMap — **gateway only** | ✓ **when `Cors__Enabled`** |
| `Cors__ExposedHeaders__0…n` | Config | Helm `cors.exposedHeaders` → ConfigMap — **gateway only** | ✗ — the response headers a deployment exposes beside the gateway's own two; the chart refuses to render an entry that is no header name, or is `*` ([ADR-393](adr/ADR-393-a-deployment-names-further-response-headers-the-gateway-exposes-to-a-cross-origin-client-3051.md)) |
| `Ingress__Enabled` | Config | Helm `ingress.enabled` → ConfigMap — **gateway only** | ✓ — true in Kubernetes, false only where the gateway is the edge (Compose) |
| `Ingress__TrustedNetworks__0…n` | Config | Helm `ingress.trustedNetworks` → ConfigMap — **gateway only** | ✓ **when `Ingress__Enabled`**; CIDRs of the LB/Ingress, without which the rate limiter partitions everyone together |
| `RateLimits__*` | Config | no chart renders it — **gateway only** | ✗ — the gateway's budgets, defaulting in `GatewayRateLimitOptions` and set by the stress run's override alone ([ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)), and the host refuses to start on one the limiter would reject |
| `ReverseProxy__Routes__<id>__*` | Config | Helm `routes` → ConfigMap — **gateway only** | ✗ — a deployment's own routes, beside the ones the image ships ([ADR-280](adr/ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)) |
| `ReverseProxy__Clusters__<id>__*` | Config | Helm `clusters` → ConfigMap — **gateway only** | ✓ **for each cluster a route above names** |
| `RoutePermissions__0…n` | Config | Helm `routePermissions` → ConfigMap — **gateway only** | ✓ **for each permission a route above names that the gateway does not register itself** (§10.2) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Config | Helm `observability.otlpEndpoint` → ConfigMap | ✓ — **every host**. The SDK does default, which is the argument for requiring it rather than against — see above |
| `OTEL_SERVICE_NAME` | Config | Helm `observability.telemetryName` → ConfigMap, absent on every chart but `web-bff-assistant` | ✗ — a host's release under a chart of its own reports a name of its own, which §15.5's canary tells it from the first by ([§13.2](13-observability.md), [ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)) |
| `OTEL_RESOURCE_ATTRIBUTES` | Config | Helm — derived from `canary.enabled`, never set by hand | ✓ — **every host**, as `deployment.track=stable` or `=canary`. §15.5's rollout compares the two tracks and this is what tells them apart ([ADR-022](adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)); in a cluster the deployed collector writes the pod's `resource.opentelemetry.io/deployment.track` annotation over it ([ADR-224](adr/ADR-224-the-deployed-collector-files-a-pods-telemetry-under-the-service-name-and-track-its-chart-states-2166-amending-adr-022.md)) |
| Host-specific keys | Config or Secret | Helm values → ConfigMap, or External Secrets | ✓ **for the host whose code reads them**, which refuses to start without a required one — a key joins a chart when its host's code reads it, §15.3's exceptions apart ([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment) lists the reference domain's) |

| Kind | Source | Example |
|---|---|---|
| Non-secret config | ConfigMap → environment variables | Log level, timeouts |
| Operator switches | ConfigMap → a mounted file that reloads | Receive endpoints and worker loops switched off ([ADR-113](adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)), and a service's rules on how long a price is held ([ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)) |
| Secrets | External Secrets Operator → Kubernetes Secret | Connection strings, client secrets |
| Per-environment | Helm values file | Replica counts, resource sizing |

Environment variables use the .NET double-underscore convention, so
`ConnectionStrings__<Service>` binds to `ConnectionStrings:<Service>`. Validate
configuration at startup and fail fast — a service that starts with a missing
setting and fails on the first request is much harder to diagnose than one that
refuses to start.

**Every options type gets this — no exceptions, and it goes beside the
registration of its consumer: for `Identity:Client`, the calling host's own
`Program.cs`, or a file that holds a part of it (§9.7).** `IOptions<T>` always resolves: unbound, it
hands back a default-constructed instance. So a forgotten binding is invisible
to `ValidateOnBuild` (§4.2), the service starts clean, and the failure surfaces
as behaviour rather than as an error. `src/BFF/Web.Bff/Program.ClientCredentials.cs`
binds it:

```csharp
// Validated at start: IOptions<T> always resolves, so ValidateOnBuild cannot see a forgotten binding (§15.4).
builder.Services
    .AddOptions<ServiceIdentityOptions>()
    .BindConfiguration(ServiceIdentityOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

That is the same file that registers `CachingTokenClient` and
`ClientCredentialsHandler`; each worker that calls out under a grant of its own
registers the three in its own `Program.cs`
([Appendix E.9](appendix-e-reference-domain.md#e9-15-cicd-and-deployment)
names them). Unbound, the BFF would request a token with an empty scope and get
401s it would read as the peer's fault.

**Every options type in the solution earns it.**
`Identity:Client` holds a secret that differs per environment, `Mail` holds
the mail relay and its credential on the same terms, `Fcm` and `Apns` each
hold a push provider and its signing key on them too, `ProductImages:Store`
holds the object store's address and credential pair on them too
([§10.8](10-api-gateway.md)), `Jurisdiction`
holds what
[ADR-053](adr/ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
makes values a deployment is given — the statutory windows, and for the
service that writes to customers the language set and the time zone too —
a service that prices an order takes its table of tax rates on the same terms,
from the section
[E.9.4](appendix-e-reference-domain.md#e94-the-options-a-worker-binds) names,
and `Fulfilment` and `Delivery` each hold the give-up age
[ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
makes one — a deadline that decides whether a day's shipments, or a day's
notifications, survive a long outage, which is an operator's call and not a
build's. `RateLimits` holds the gateway's budgets ([§10.3](10-api-gateway.md)),
and `CarrierPacing` and `SendPacing` the pace of the workers that wait on a
third party, on the developer's terms the callout below states. The tempting
next one is
a `ServiceOptions`-shaped bag — batch sizes, poll intervals, retry caps — bound
to a section named for the service that no environment ever sets. It costs
nothing to write and it is not free: `ValidateOnStart` then gates boot on a
section nobody supplies, `[Required]` on any member stops every host, and
`[Required]` on none makes `ValidateDataAnnotations` decorative. There is no
third outcome, because a key that never varies has nothing to validate.

> **An options type needs at least one member that differs between
> environments.** If every value in it would be the same in Compose, in the test
> fixture and in production, it is not configuration — it is a constant that has
> been given a deployment obligation and every place it can be forgotten.
> `MaxAttempts` (§9.4), the dispatcher's tick and
> `ServiceOptions.OperationTimeout` are constants for exactly this reason.
> The saga's schedule delays (§9.6) pass on a developer's word instead: a
> developer's stack differs from production in them, because a wait of minutes
> cannot be watched by hand, and no deployed value is set
> ([ADR-128](adr/ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md)).
> The gateway's budgets and the workers' pace pass on the same word: the stress
> run's stack differs from production in them, because a run that measures the
> host cannot carry the limiter or a third party's modelled rate, and again no
> deployed value is set
> ([ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)).
> `Identity:Client` earns its options type by holding a secret that must differ
> per environment, and `Jurisdiction` earns one because a statutory window, the
> languages a customer is owed and the zone their dates are read in are facts
> about where a deployment runs: a deployment is given them (ADR-053 rule 1),
> so a developer's stack, which is no jurisdiction, carries invented ones, and
> real ones belong in a values file. A table of tax rates earns one the same
> way, and a developer's stack leaves it empty, which taxes nothing
> ([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)). `Fulfilment` and `Delivery` pass
> on ADR-052's word rather than on this test: each age is the same everywhere
> until an outage makes an operator lengthen it, and that record makes the end
> of waiting a value of the deployment so that the change is a values edit and
> not a release. The types whose keys no chart renders yet, and that start on
> defaults alone, pass on
> [ADR-343](adr/ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)'s
> word: each holds a value a deployment may come to need otherwise, and takes a
> chart change first when one does. The section that prices what stands beside
> an order's goods earns its type as the tax table does: only the deployment can
> say what delivery costs
> ([ADR-346](adr/ADR-346-what-an-order-is-charged-beside-its-goods-is-a-chart-value-the-rollout-holds-empty-2493.md)).

Where the binding sits matters as much as the call itself. Binding beside the
consumer is what makes "the gateway needs no client credentials" true *by
construction* rather than by remembering — the gateway registers no client
that calls a peer, so it neither binds `Identity:Client` nor demands it. A
binding hoisted into `Common.Web` for tidiness would re-impose the requirement
on every host and put us back where §15.3 started.

`[Required]` is what makes `ValidateDataAnnotations` do anything — a bound
options class with no annotations validates successfully while empty. The
class is
`src/BuildingBlocks/Common.Infrastructure/Identity/ServiceIdentityOptions.cs`:

```csharp
public sealed class ServiceIdentityOptions
{
    public const string SectionName = "Identity:Client";

    [Required] public string ClientId { get; init; } = "";

    [Required] public string ClientSecret { get; init; } = "";

    [Required] public string Scope { get; init; } = "";
}
```

> **A required setting is a deployment obligation.** `ValidateOnStart` turns a
> missing value into a refusal to boot, which is the right trade — but only if
> every environment supplies it. Adding a `[Required]` field means editing
> **three** places in the same change: Compose (§14.1), the Helm values (§15.3)
> and the secrets inventory (above). A gate with nothing behind it does not
> harden the service; it stops it.
>
> **The integration-test fixture (§12.4) is the fourth, and it fails first.**
> `WebApplicationFactory` builds the real host, so `ValidateOnStart` runs there
> too — a missing key throws `OptionsValidationException` out of
> `InitializeAsync` and takes down the whole suite before one assertion runs.
> It is also the one environment where the correct value is a *fake*: the
> fixture must supply something that satisfies `[Required]` and is unmistakably
> not a credential, because a test that passes with a real secret in it is a
> test that will one day be run against something real.
>
> This is also the argument for *not* making things configuration. The service
> name is in no bound options type, `ServiceIdentityOptions` included — it
> comes from `IHostEnvironment.ApplicationName`, which is always populated,
> needs no binding, and therefore cannot fail to start. It is the name §13.2
> puts on traces unless the host's release under a chart of its own sets
> `OTEL_SERVICE_NAME`, which is read without a binding too
> ([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).

The service-wide constants that are genuinely not configuration stay static —
not bound, not validated and not deployable, a compile-time invariant — as
`src/BuildingBlocks/Common.Web/ServiceOptions.cs` holds them:

```csharp
public static class ServiceOptions
{
    /// <summary>The deadline a service's request meets, above every outbound total a request waits on (§9.7).</summary>
    /// <remarks>Below the gateway's own deadline and inside <c>HostOptions.ShutdownTimeout</c> (ADR-066).</remarks>
    public static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(20);
}
```

## 15.5 Release strategy

Canary: route traffic to the new version up the ladder
`deploy/canary/canary.json` holds as `steps` — a `weight` of 5%, 25% and 50%,
each held for its `dwellMinutes` of ten while error rate and p99 are watched,
then 100%. Roll back automatically if either metric regresses beyond that
file's `thresholds`. The p99 leaves out what was exported in the first minutes
of each dwell, `WARM_UP_MINUTES` in `deploy/canary/analysis.py`, on both
tracks: a new pod's first messages are its slowest and the stable track is
warm. The error rate covers the whole dwell. So a release slow only while it
starts may be promoted, and its failures while it starts still count
([ADR-449](adr/ADR-449-the-canarys-p99-leaves-out-a-warm-up-longer-than-an-export-interval-3297-amending-adr-047.md)).

**The mechanism is replica-weighted and it is
[ADR-022](adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md).**
The canary is a second Helm release of the same chart whose pods answer to the
same Service, so the share it serves is `canary / (stable + canary)`. No mesh
and no rollout controller — and no ingress-controller weight either, which is
disqualified by topology rather than taste: this platform has one Ingress, the
gateway's ([§10.1](10-api-gateway.md)), and everything behind it is reached by
Service name, so an edge weight cannot canary a service at all.

**One release is off the ladder.** The BFF's assistant release holds each
conversation in its one replica's memory, so a canary, being a second pod,
would split conversations the gateway sends to one Service
([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).
Its descriptor says so in `offLadder`, its chart states `strategy: Recreate`,
and the rollout upgrades it in place, ending every open conversation; the
steps that climb run only for a release on the ladder, and the commands they
ask refuse one off it, so a lost condition stops rather than scales.
[`deploy/canary/README.md`](../../deploy/canary/README.md)'s check 16 holds
the workflow to that.

A second kind of release is off the ladder for another reason. The
`payments-worker` release serves the probes and consumes nothing: its loops
pace themselves and dial out, so it
emits no series a rung could judge it on
([ADR-250](adr/ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)).
Its descriptor declares no signal and says why in `offLadder`; its chart
keeps the default rolling update and its disruption budget, and the same
step upgrades it in place, a pod at a time.

**Two things the ladder above does not say.**

**The weights are ceilings, not targets, because a replica ratio is
quantised.** `deploy/canary/analysis.py` takes the largest canary that stays
within the requested weight and **refuses** where even one pod overshoots,
naming the stable replica count that would satisfy the step. At §15.3's
`replicaCount: 3` a single canary pod already serves 25%, so the 5% rung above
is unreachable until the stable track is scaled to **19** — which the rollout
does, deliberately and before anything rolls, rather than quietly serving five
times the blast radius under a label that says 5%. `autoscaling.maxReplicas` is
20 on every chart that autoscales but one, so on those 19 plus one canary is
exactly the ceiling. **The gateway's is 30** — every external request passes
through it — so there 19 is simply what 5% needs rather than all the chart
allows, and its autoscaler can still climb past the canary's stable count
during a dwell. **A worker's chart does not autoscale at all**, and §15.3 says
why, so no `maxReplicas` bounds it: the first rung scales its Deployment and
there is no floor to raise with it. The 19 is a property of the weight, not of
every HPA.

**The two tracks are told apart by `deployment.track`**, a resource attribute
the chart supplies through `OTEL_RESOURCE_ATTRIBUTES` (§15.4). A cluster does
not take the sender's word for it: each pod states its service name and track
as annotations, and the deployed collector writes them over what the pod
reports
([ADR-224](adr/ADR-224-the-deployed-collector-files-a-pods-telemetry-under-the-service-name-and-track-its-chart-states-2166-amending-adr-022.md)).
`service.version` is the obvious discriminator and is not one:
[§13.2](13-observability.md)'s `BuildInfo` strips the source-revision suffix on
purpose, and no host sets an assembly version — the building blocks set one
(ADR-149, ADR-263), and `BuildInfo` reads the entry assembly, so a host that
holds them still reports its own — so every build in the platform reports
`1.0.0`.
Without a discriminator the analysis compares a
release against itself, which passes every time — including on a canary that is
on fire.

**"Error rate and p99" are read per signal, and a workload is judged on every
signal it receives:
[ADR-047](adr/ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md).**
A workload declares its signals in its descriptor (§15.3) — its HTTP
requests less the health probes, its MassTransit consumes, its saga messages,
or any of them together — and each must be observed, reach the plan's minimum
sample on its own and pass, or the step rolls back. A service that registers a
consumer or a saga is judged on it unless the plan argues an exemption, and
the plan's gate is what holds it to that. A message's duration is compared
with the stable track only, because [§13.6](13-observability.md) owns no
threshold for it.

**Every fact the analysis derives from source is read from the revision the
image tag names, which is what the tag is for:
[ADR-050](adr/ADR-050-the-rollout-reads-the-images-facts-from-its-revision.md).**
The probe exclusion, the consumer and saga registrations that decide which
signals a workload owes, and its entry assembly are all scanned out of
`src/`, and the rollout job checks out `main` while the tag may name any
other revision. §15.2 tags both of a service's images with the commit they
were built from, so the rollout resolves the tag and reads that commit's
`src/`. It reads **only the workload being rolled** from it — the others
are running images built from other revisions — and it judges **each track
on its own image's probe routes**, taking the stable track's from the
release it is replacing. The ADR owns why; what does not move is the chart,
the thresholds and the gates themselves, which describe this rollout rather
than either image.

> **A canary that cannot be measured is worse than no canary**, and the failure
> is silent in one direction only. A query spelled with the wrong label matches
> no series; an absent series is read here as a rollback, never as health — the
> rule §15.1's SLO run already applies — so the mistake yields a rollout that
> can only ever fail, ten minutes at a time. That is the safe direction, and it
> is safe by construction rather than by luck.

Because database migrations run ahead of the deploy and old code may still be
serving traffic, **every migration must be backward compatible with the previous
release** (section 7.4). A canary rollback with an incompatible schema change is
unrecoverable without downtime, which defeats the point of the canary.
Which revision the previous release is, how many back must work and who approves
an exception are
[ADR-440](adr/ADR-440-the-running-version-is-the-one-main-holds-and-the-one-a-release-serves-3043.md)'s.
[The release gate](../../.github/release-gate/README.md) compares definitions at the rollout, and refuses a roll that
breaks a version an installed release serves. What it does not read is its README's.

**The messaging equivalent is the same shape and it is owned by
[§9.2](09-messaging.md): consumer capability ships before the producer that
uses it.** A schema and its code are not the only pair the canary puts side by
side — two releases of the same chart consume the same queues, so a message
type or a vocabulary member the new build emits can be handed to the old one.
The rule is stated in §9.2 with both of its failure modes; what belongs here is
what it costs the ladder.

**A release that adds a binding to an existing endpoint *and starts publishing
on it* cannot be canaried, and that is a real limitation rather than a
caveat.** The two other rollout hazards
this chapter names are separable in time: a migration runs ahead of the deploy,
and a new vocabulary member can be taught to the consumer one release early.
A binding cannot, because the consumer and the producer are the same
deployable — the build that declares `Event<T>` is the build that starts
publishing `T`. So for the duration of the ladder the old track is bound to
neither, and every message of that type it is handed goes to `<queue>_skipped`.

Two ways out, and the first needs the owner's approval:

- **A non-overlapping cutover** — scale the stable track to zero before the new
  one takes traffic. This is not a canary and should not be called one: it
  trades the progressive-confidence property for correctness, so it is an
  exception on
  [ADR-440](adr/ADR-440-the-running-version-is-the-one-main-holds-and-the-one-a-release-serves-3043.md)'s
  terms.
- **Split the release in two** — one that declares the consumer and publishes
  nothing new, then one that starts publishing. This keeps the ladder for both
  halves and is the same expand/contract move §7.4 makes for a column. It costs
  a release and is usually the right answer.

**A third case is neither of those and is the one to recognise early: the
producer is another service.** Adding a binding for a type some *other* service
already publishes means the queue starts receiving it the moment the new
replica's bus starts, and the stable track — old build, same queue, no consumer
— skips its share for the rest of the ladder. Splitting this release does not
help, because the producer is in neither half of it. What works here is a
**new receive endpoint**: a queue of its own that old replicas never read from,
which is how this platform already separates `ordering-catalog-events`,
`ordering-stock-events` and `ordering-commands`. It is not available to a saga,
whose correlated events must share one queue — which is precisely why the split
is the saga's answer and a new endpoint is the cross-service one.

**Either way `<queue>_skipped` is alerted on ([§13.6](13-observability.md)), so
choosing wrong is meant to be loud rather than silent** — subject to the
deployment prerequisite
[ADR-026](adr/ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
states, since per-queue broker metrics are not something this repository
configures. That alert is what makes this section's rule enforceable; without
it, a rollout that loses messages looks exactly like one that does not.

**No feature flag is adopted.** A flag that deploys the code dark and enables
it for internal users, then for customers, asks a question about a caller, and
no host here evaluates one. So the vocabulary case above takes the split
release, not a flag that stays off until every consumer is upgraded. What the
platform has is the kill switch that does not require a rollback, for the three
services [ADR-104](adr/ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)
lets an operator stop and for the one worker another decision adds
([ADR-252](adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)):
each receive endpoint and each worker loop of such a host is switched off by
name from a mounted file that reloads, with no restart
([ADR-113](adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)),
and an endpoint off when its pod's bus is configured is not configured until it
is switched on, so the pod consumes nothing from it
([ADR-144](adr/ADR-144-a-receive-endpoint-switched-off-when-its-bus-is-configured-is-not-configured-until-its-switch-is-on-1289-amending-adr-113.md)),
though its queue and bindings are declared as the pod starts
([ADR-145](adr/ADR-145-a-receive-endpoint-off-at-start-has-its-topology-declared-by-a-bus-that-only-deploys-it-1360-amending-adr-144-and-adr-026.md)).

---

[← §14 Local development](14-local-development.md) · [Index](README.md) · [Appendix A →](appendix-a-adrs.md)
