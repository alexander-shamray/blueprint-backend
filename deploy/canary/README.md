# Canary rollout

§15.5's progressive delivery, as data and one decision function.
[ADR-022](../../docs/backend-architecture/adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)
records the mechanism.

**Nothing here has reached a cluster that lasts.** The rollout's own steps run
daily on a throwaway one, for one workload and with a shorter dwell, which
[`tools/cluster/README.md`](../../tools/cluster/README.md) owns. There is no dev, staging or
production environment for this repository and no kubeconfig. There is a
registry, GHCR, and the rollout verifies what CI pushed there before Helm runs
([ADR-109](../../docs/backend-architecture/adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)).
`.github/workflows/deploy.yml` is `workflow_dispatch` only for that reason — a
canary on `push` would fail on every merge for want of a cluster, and a
pipeline that is red by design trains everybody to ignore it. This is the third
artefact of that kind: PR-23 shipped charts nothing installed then and PR-24
alert rules no Prometheus loaded.

What is asserted, and by what, is the whole of the next two sections.

## What runs

```bash
py -3.14 -m unittest discover -s deploy/canary   # the arithmetic and the verdict
py -3.14 deploy/canary/canary.py check           # the plan against this repository
```

Stdlib Python, no dependencies, no SDK, no `helm`, no Docker — the licence
gate's terms, which is why the gate can run before anything is built.
`deploy/helm/smoke.sh` covers the other half: it renders the canary track of
every chart and asserts what comes out.

### Layout

`canary.py` is the one command line the workflow calls; what each subcommand
answers lives in a module cut by the reason it changes. A module imports only
from those above it, and `test_canary.py` holds the table's order to that.

| File | What it is |
|---|---|
| `canary.json` | §15.5's ladder and the thresholds |
| `deployables/` | One descriptor per deployable, which the section below owns |
| `descriptor_model.py` | `canary.json` and the descriptors as data: loading them, and what the rollout asks of them (`chart`, `images`, `migrated-by`, `migrates`, `shared-values`, `values-agree`, `empty-until`, `values-empty`) |
| `release_inputs.py` | The release inputs refused before Helm reads them (`validate-tag`, `validate-digest`, `verified-digest`, `attested-image`, `revision`, `installed-tag`) |
| `csharp_sources.py` | What the rollout reads out of `src/`: host assemblies, consumer and saga registrations, health routes. Under `analysis.py` because the `http` query excludes the probe routes it finds |
| `analysis.py` | The weight arithmetic (`required`, `plan`), the signals and their PromQL templates, and the promote/rollback verdict (`analyse`) |
| `workflow_reads.py` | How `deploy.yml` and `smoke.sh` read the descriptors (`smoke-cases`) |
| `rollout_gate.py` | Checks 12 to 16, and check 1's bound on the rollout job's timeout: what the rollout's steps do with the facts the descriptors give them |
| `repo_gate.py` | `check`: the plan and the descriptors held against the sources, the alerts, the charts, `smoke.sh` and the workflow, and `SOURCE_INPUTS` |
| `canary.py` | The command line: arguments and exit codes |
| `read_prometheus.py` | The one file that talks to anything. Runs `analysis.py`'s queries for the signals a workload declares and writes what came back |
| `fixtures/` | Output a tool really printed, which the suite reads: `cosign verify -o json` for a published image, what `verified-digest` is tested against, and `gh attestation verify --format json` for it, without the signature bundle, for `attested-image` |
| `test_*.py` | One suite per module, named for it; `test_canary.py` holds the command line and the layering. Together they are the assurance this tree gives; `tools/cluster/` runs the rollout. `canary_testing.py` holds what more than one of them builds, and `test_reference_services.py` what the plan says of the sample services, so that the rest stands without them |

## A deployable is one descriptor

Every deployable is described once, by a JSON file under `deployables/` named
for its Helm release: `deployables/gateway.json` is the release
`gateway`. §15.3 states the rule; this is the schema, and what reads it:

- `deploy.yml` holds a dispatch to its descriptor through `canary.py chart`,
  and `realm.yml`'s scheduled job loops over `canary.py workloads`;
- `canary.py` plans, checks and judges each one, through the modules above;
- `deploy/helm/smoke.sh` takes its cases from `canary.py smoke-cases`.

None of them lists a deployable by hand. Check 8 and the suite hold the
workflow to that where a `workload:` key carries its own `options:` or
`type: choice`, in block form or in a flow mapping on its key line, and miss
a quoted key, a flow mapping that continues below its key line, and a list in
a `run:` step. They hold the smoke run to it where its list is a literal word
in a plain or declared assignment to a `*CHARTS` name, or a chart's name as a
word
of a `for` loop's list, bare or in a `{a,b}` brace list. They miss a list
built by `read -ra`, `printf -v` or `mapfile`, an indexed assignment,
indirection, a sequence, a parameter-expansion default such as
`${X:-gateway}`, and a name in a word that holds an expansion, such as the
path `"$DIR"/gateway`. A chart left out of `SERVICE_CHARTS`, however it is
written, fails `smoke.sh`'s own comparison against the chart directories.
The parts `smoke.sh` sources from `deploy/helm/smoke/` are read with it.
Adding a deployable to the deployment is its descriptor, its chart and the
umbrella's dependency on that chart; `smoke.sh` and check 4 refuse any one of
them without the others. Its image and any credential-bearing capability are
entries in lists kept separately, which §15.3 names with their owners.

| Field | What it is |
|---|---|
| `serviceName` | The entry assembly, which §13.2 makes the `service_name` every query selects on unless `telemetryName` is set — not the chart's name, because a query spelled in the deployment's vocabulary matches no series and an empty result rolls every canary back |
| `telemetryName` | The `service.name` a host's release under a chart of its own reports instead of its `serviceName`, which its chart sets as `observability.telemetryName`; absent, the release reports its host's own, and no two descriptors may report one name (ADR-153) |
| `chart` | The directory under `deploy/helm` the release installs; one descriptor per chart |
| `source` | The host's tree under `src/`, which `smoke.sh` holds the chart to |
| `signals` | What the workload is judged on, from `analysis.py`'s `SIGNALS` (ADR-047) |
| `httpExemption`, `consumeExemption`, `sagaExemption` | The argument for a signal check 9 finds owed and the workload does not declare |
| `migratedBy` | The workload whose chart's hook migrates this one's schema, named exactly when `smoke.database` is true and `smoke.migrator` false; the rollout refuses a tag whose revision is not the one that release serves (ADR-118, ADR-122), and that release's tag while this one serves any revision but its own (ADR-122) |
| `sharesValues` | The workloads whose release is given a value this one is too, each with the dotted values paths both read, declared on one of the two descriptors; the rollout refuses either release while the two differ (ADR-125) |
| `emptyUntil` | Each dotted values path whose rows a revision older than the one named, a whole commit object name, misreads; the rollout refuses this release while the path names anything and either track serves an older revision (ADR-126), and refuses an older tag while the stable track serves that revision or later (ADR-127) |
| `offLadder` | The argument for a release that rolls in place under its chart's `Recreate` rather than up the ladder, named when the chart states `strategy: Recreate`, or under a rolling update for a workload that declares no signal (ADR-250); `canary.py ladder` answers `off` for it, `required`, `plan` and `analyse` refuse it, and `smoke.sh` renders it no canary, with no disruption budget under `Recreate` (ADR-153) and with one under a rolling update (ADR-250) |
| `smoke.migrator` | Whether the chart renders §7.4's migration Job |
| `smoke.database` | Whether the chart mounts a database connection, with a Job or, under `migratedBy`, without one |
| `smoke.autoscaled` | Whether the chart runs an HPA or a fixed replica count (§15.3) |
| `smoke.capabilities` | The credential-bearing capabilities the chart may turn on, in `smoke.sh`'s vocabulary; the library refuses each on every other chart, and `smoke.sh` holds the two to each other |
| `smoke.overlay` | The `key=value` settings a render of this chart cannot do without and no other chart may carry, passed as `--set-string` |

The `smoke` fields are declared rather than read from the chart's values,
because a branch driven by the file it judges asserts nothing. Every value
`smoke.sh` reads is one word, and check 4 refuses one that is not.

## What it asserts

`canary.py check`'s checks, in order; the sixth is about itself:

1. The ladder climbs through weights from 1 to 100%, ends at 100%, and every
   rung but the last dwells a whole number of minutes above `analysis.py`'s
   `WARM_UP_MINUTES`, the dwells and one climb upgrade's `--timeout` per
   rung, the longest the climb passes, together inside the rollout job's
   `timeout-minutes`.
2. Every threshold `analyse` reads is present — it indexes them, so a missing
   key would be a `KeyError` with a canary already serving traffic — and so
   is an integer `tolerance.weightOvershootPoints` that leaves every weight
   plus it above zero, which `required` and `plan` divide by.
3. The absolute thresholds **are** §13.6's alert thresholds, read out of
   `platform-alerts.yaml` rather than restated. A canary tuned looser than the
   alert promotes a release and then pages about it. So are the selectors for
   what fails, what is timed and which routes are probes, in any order; the
   tags they read `Common.Web`'s `RequestMetricTags` must declare.
4. Each workload's key is a Helm release name, its `serviceName` is an entry
   assembly this solution builds, its `chart` is a chart under `deploy/helm`
   that no other descriptor names, its `source` holds that assembly's
   project, its `smoke` block is one `smoke.sh` can read, and its
   `migratedBy` is present exactly when its chart has a database and no Job,
   naming another workload whose chart runs one. Its `sharesValues`, where
   present, names other workloads, each with dotted values paths, and a pair
   is declared on one of its two descriptors alone. Its `offLadder` argues,
   and is present whenever its chart states `strategy: Recreate`, and
   otherwise only where it declares no signal (ADR-250); its
   `telemetryName` is the name its chart sets and not its `serviceName`; its
   `serviceName` is the one its chart states as `observability.serviceName`
   (ADR-224); and no two descriptors report one service name (ADR-153).
5. Every series the query templates read is vouched for: either a loaded alert
   reads it — and `deploy/observability/check.py` has already established
   that something publishes it — or it is an instrument of a meter
   `Common.Web`'s `ObservabilityExtensions` registers, which is how
   MassTransit's series qualify — and those only as exact entries in
   `EXPORTED_SERIES`, verified against the MassTransit versions in
   `MASSTRANSIT_VERIFIED`, and the check fails when the pin in
   `Directory.Packages.props` is none of them. Deleting the registration fails
   it too.
6. The parser found host assemblies at all, so check 4 cannot pass
   vacuously.
7. Both of `deploy.yml`'s triggers cover every path in `SOURCE_INPUTS`.
8. `deploy.yml` reads the descriptor list with no menu in a form
   [the descriptor section](#a-deployable-is-one-descriptor) says it finds, and
   every deployable it can roll is one `smoke.sh` renders — read through
   `canary.py smoke-cases`, with no hand list in a form
   [the descriptor section](#a-deployable-is-one-descriptor) says it finds.
9. Every workload on the ladder declares at least one signal `analysis.py`
   defines, and one that declares none is off it (ADR-250); and a
   service whose tree registers a MassTransit
   consumer declares `consume`, and one that registers a saga declares `saga`,
   or carries a non-empty `consumeExemption` or `sagaExemption` — which fails
   on a service with nothing to exempt, or beside the signal it exempts. A
   declared `consume` or `saga` needs its registration, and a workload that
   does not declare `http` argues a non-empty `httpExemption`, since every
   workload is an ASP.NET Core host.
10. The probe-route scan finds the routes `MapHealthChecks` maps in `src/`,
    and every call site's route is a literal. The `http` templates' exclusion
    is derived from those routes, so a new probe route is excluded without an
    edit, and one the scan cannot read fails the plan — and refuses to render
    an `http` query — rather than counting as traffic again.
11. `canary.json` holds the ladder, the tolerance and the thresholds, and
    nothing else: a plan carrying query text again is refused rather than
    ignored beside the templates that run, and one carrying workloads beside
    the descriptors is refused as it loads.
12. `deploy.yml` still hands each image's own tree to everything that reads
    `src/` — ADR-050's binding, and any piece of it can go missing while
    every command in the rollout still runs, every other check here still
    passes, and the facts above quietly describe the checkout again.
13. While any descriptor names `migratedBy`, `deploy.yml` asks
    `canary.py migrated-by` for the dispatched workload and holds the tag's
    revision to the migrating release's by ancestry in both directions
    (ADR-118, ADR-122), and asks `canary.py migrates` and holds each host it
    names to the dispatched workload's stable revision (ADR-122). So a host
    never rolls ahead of the schema another chart migrates, nor stays behind
    a migration that release runs.
14. While any descriptor names `sharesValues`, `deploy.yml` asks
    `canary.py shared-values` for the dispatched workload and compares each
    key between the values the release will be installed with, its own
    overrides coalesced over the checked-out chart's, and the peer's running
    values through `canary.py values-agree` (ADR-125), and refuses a shared
    key the rollout sets with its own `--set`. So two releases a deployment
    gives one value never roll while they disagree on it.
15. While any descriptor names `emptyUntil`, `deploy.yml` asks
    `canary.py empty-until` for the dispatched workload, holds the named
    revision to both the stable track's and the tag's by ancestry, and
    refuses a tag that lacks it while the stable track carries it
    (ADR-127). Where either track lacks it otherwise, it holds the key empty
    in the values check 14 compares, after they are written, through
    `canary.py values-empty` (ADR-126), and refuses a key the rollout sets
    with its own `--set`. So a release never names a value while a worker
    that misreads its rows claims from the same table, and never rolls back
    to such a worker past rows it may have left.
16. While any descriptor names `offLadder`, `deploy.yml` asks
    `canary.py ladder` for the dispatched workload in a step `id: ladder`,
    runs each step that asks `required` or `plan` only on `on` and passes
    `required` the workload, and upgrades the release in place, scaling and
    installing nothing else, in a step run only on `off` (ADR-153). So a
    release that holds what it serves in one pod never gets a second, and a
    step that lost its condition is refused by `required` before it scales.

## What a workload is judged on

[ADR-047](../../docs/backend-architecture/adr/ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md)
is the decision; this is where it lives. A workload declares `signals` in its
descriptor, and `read_prometheus.py` fetches those and no others. The
signals and their thresholds are `analysis.py`'s `SIGNALS`, and their queries
are `queries()`, one template per signal and role, which the suite pins as
golden strings:

- **`http`** is ASP.NET Core's request histogram, less the probe routes. It is
  held to both of §13.6's absolute numbers, on what that section calls a failed
  request and with the event streams it leaves out of the duration.
- **`consume`** is MassTransit's consume counters and duration histogram. Its
  fault rate is held to §13.6's error threshold; its duration is compared with
  the stable track only, because no alert owns a consume-duration number.
- **`saga`** is MassTransit's saga instruments, judged on the same terms as
  `consume`. A state machine's messages are counted there and not on the
  consume series, so healthy consumers cannot carry a failing saga.

A series born inside the window counts whole, at its value: `rate` and
`increase` measure from a series' first sample, and a new pod's first failures
are in it. The denominators count the same way, so the two stay one ratio.

**The p99 leaves the window's first `WARM_UP_MINUTES` out**, on both tracks. A
new pod's first messages are its slowest, and the track it is compared with is
warm. The cut is by when a sample was exported, not by when a message was
handled, so the warm-up is longer than the SDK's export interval and a scrape's
delay together: a pod that is up when the dwell begins exports first before it.
One the autoscaler starts so late that its first export misses the cut has its
first messages counted. Failures in the warm-up still count, and a
release that is slow only while it starts may not be caught.
[ADR-449](../../docs/backend-architecture/adr/ADR-449-the-canarys-p99-leaves-out-a-warm-up-longer-than-an-export-interval-3297-amending-adr-047.md)
is the decision and holds what was measured.

Every declared signal is compared with the stable track on both metrics, and
every declared signal must reach `minimumRequests` on its own: a workload is
promoted only when each thing it does was observed doing it.

## What it does not

This is what the suite and `check` leave. The cluster run
([its README](../../tools/cluster/README.md)) puts the `consume` queries to a
Prometheus and answers for nothing else below.

- **It reaches no cluster and no Prometheus.** The weight arithmetic and the
  verdict are pure over their arguments; the gate and the templates read the
  repository, and the workflow fetches and acts.
- **It does not validate PromQL.** The templates are strings, and their golden
  tests pin the text rather than that Prometheus parses it. A syntax error
  in one surfaces at the end of a ten-minute dwell, when Prometheus refuses
  the query: `read_prometheus.py` exits before writing any readings, the step
  fails before the verdict runs, and the workflow's cleanup removes the
  canary — so it fails safe and slowly rather than unsafely.
- **It does not hold the weight against a voluntary disruption.** The
  PodDisruptionBudget belongs to the stable release and its selector matches
  both tracks, so it constrains the total rather than the stable count: a node
  drain during a dwell can evict stable pods and leave the canary serving more
  than the rung asked for. The verdict is still measured rather than assumed —
  `analyse` reads both tracks' real numbers — so the cost is exposure for one
  dwell, not a wrong decision. ADR-022 records why the temporary stable-track
  budget that would fix it is deferred.
- **It does not establish that a replica ratio is a traffic ratio.** kube-proxy
  spreads *connections*, not requests. Keep-alive, HTTP/2 multiplexing to the
  gRPC listener, or a client that opens one connection and holds it will all
  under-deliver the weight, and nothing short of a cluster can measure that.
  ADR-022 names it as owed.
- **It does not establish the exported spelling of MassTransit's series.**
  The instrument names are MassTransit's defaults at the pinned version and the
  meter registration is checked, but the unit suffixes — `ea` on the counters,
  `ms` on the histogram — become `_ea` and `_milliseconds` under the
  OTLP-to-Prometheus mapping the deployed backend applies, which nothing here
  reaches. A wrong spelling matches nothing and rolls back, like the
  `deployment_track` requirement below.
- **It does not establish that the consume share is the replica share.** The
  tracks are competing consumers on one queue, so the canary's share of the
  messages follows prefetch and processing speed rather than the pod ratio
  `plan` computed.
- **It cannot see an ad-hoc `--set` at deploy time**, the same reach
  `deploy/helm/README.md` states for the chart gate.
- **It does not establish that `deployment_track` is a label on the deployed
  backend's series.** `deployment.track` is a *resource* attribute, and the
  standard OTLP-to-Prometheus mapping puts only `service.name`,
  `service.namespace` and `service.instance.id` on each series — the rest go to
  `target_info`. §14.1's collector copies this one attribute onto the datapoint
  with a `transform` processor, and **the deployed collector must do the
  same**. Without it every query matches nothing, which this reads as an absent
  series and rolls back: every rung, on a healthy canary. The requirement is in
  ADR-022; nothing here can check it, because the cluster's collector is not in
  this repository. Nor can it check ADR-224's: that the deployed collector
  associates each sender with its pod by the connection alone, overwrites the
  `service.name` and `deployment.track` a sender reports with that pod's
  annotations, and, before ADR-022's copy, deletes every datapoint attribute
  whose name escapes to the `service_name` or `deployment_track` label.
  Without all three, any pod with telemetry egress can report another
  service's canary.

## The two things worth knowing before reading the code

**The requested weight is a ceiling, not a target.** `plan` returns the largest
canary that stays *within* it and refuses where even one pod overshoots, naming
the stable replica count that would satisfy the step. A replica ratio is
quantised, so §15.5's 5% needs 19 stable replicas; at the chart's default of 3,
one canary pod is already 25%. The refusal is the deliverable — rounding to the
nearest expressible weight is how a step labelled 5% comes to serve five times
the blast radius anybody authorised.

**There is no third verdict.** Promote or roll back, and every doubt resolves to
the second: an absent series, a declared signal nobody fetched or one too quiet
to judge, a breach, or a regression against the stable track. That is
affordable because of what the mechanism is — the canary is a second
Deployment and the stable release is never touched, so a rollback costs the
canary's own pods and nothing else. When rolling back is cheap, "inconclusive"
is not caution, it is a canary left serving traffic on nobody's authority.
