# `deploy/observability/`

Alerts, dashboards and the SLO run, as code.

[§13.8](../../docs/backend-architecture/13-observability.md) requires it:
*"Dashboards are **code**, checked into `deploy/observability/` as Grafana JSON
or equivalent. A dashboard clicked together in a UI is lost with the instance
and cannot be reviewed."* The alert rules and the k6 run are here on the same
argument.

```
alerts/
  platform-alerts.yaml    LOADED
  platform-alerts.test.yaml  its `promtool test rules` cases, run in CI
  awaiting-signal.yaml    NOT loaded — their instrument does not exist yet
dashboards/
  golden-signals.json     RED per service, plus §13.7's two request rows
  outbox.json             the two lanes of §9.4, kept apart
  correlation.json        one request's log lines and traces, by its id
slo/
  slo.js                  the k6 SLO run of §13.7 and §15.1
stress/
  stress.js               the k6 stress run: users rising in steps to a knee
  sample.mjs              Docker and SQL Server readings while it runs
  summarise.mjs           the per-step table and the knee, afterwards
check.py                  the gate — run it before pushing
Dockerfile                the loaded rules and the dashboards, as an image
```

## The gate

```bash
py -3.14 deploy/observability/check.py
```

Stdlib Python, no dependencies, no restore — the licence gate's terms, and for
the same reason: it reads text, so it can run before anything is built. CI runs
it in `.github/workflows/observability.yml`, path-filtered.

It does not evaluate a rule. The same workflow's `rules` job does, over
`alerts/platform-alerts.test.yaml`, with the `promtool` of the image
`deploy/compose/infrastructure.yml` pins; by hand, from the root:

```bash
docker run --rm -v "$PWD/deploy/observability/alerts:/rules:ro" -w /rules \
    --entrypoint /otel-lgtm/prometheus/promtool grafana/otel-lgtm:<tag> \
    test rules platform-alerts.test.yaml
```

It asserts the following. The first two are §13.9's pairing in both directions;
the middle ones are §13.6's third leg — *"an alert has three parts: a condition,
a signal and a procedure"* — and the seventh is the gate watching its own
inputs.

| | |
|---|---|
| 1 | Every alert names a runbook, and that runbook exists |
| 2 | Every runbook is named by an alert |
| 3 | No alert is defined in both rule files |
| 4 | Every metric a **loaded** rule reads is published by something |
| 5 | Every metric an **awaiting-signal** rule reads is published by **nothing** |
| 6 | Every dashboard panel's metric is published; a dashboard that takes a correlation id compares it with the name §10.4's scope writes, or with `trace_id`, and with the first at least once |
| 7 | The workflow's triggers cover every path outside this tree that the gate reads |
| 8 | Every service with a Domain project hosts §9.4's dispatcher and one with none hosts none; every service hosting it publishes its gauges or is on a declared exemption |
| 9 | §13.6's and §13.9's tables name exactly the runbooks on disk, both ways, but for those `removed-runbooks.txt` lists |
| 10 | The published image copies the loaded rule file and the dashboards, and nothing else |
| 11 | Every label a loaded rule or a panel groups by, joins on or matches is one the metric is written with, and every value matched is one the code records |

**Check 11 reads the labels and their values from the C# and copies neither.** An instrument kept in a field
carries the labels its own `Add` and `Record` calls name. An observable gauge is written by a callback the scan
cannot follow, so it is held to its file's literals, and a label a neighbouring gauge in that file carries passes.
A label in `on (…)` is asked of both sides of the join, though not whether an aggregation there has dropped it.
`LABEL_VALUES` says where each compared value is written, `OPEN_LABELS` names the labels whose values no source
here decides, and an exporter's labels stand beside its metric in `EXTERNAL_METRICS`.

**Check 9 is checks 1 and 2 aimed at the chapter instead of the rule files.**
Those two pair `alerts/*.yaml` with `docs/runbooks` and never open
`13-observability.md`, so the prose the rule files were written *from* was the
one inventory here nothing read — and it drifted: a thirteenth condition landed
and five prose sites went on saying twelve, with this gate green throughout
because it has never counted anything ([#155](https://github.com/alexander-shamray/blueprint-backend/issues/155)).

**Counting is still not the fix, and the numerals were dropped rather than
corrected.** A total in front of a table only records how stale the sentence
is. What check 9 pins is the table, which is the claim a reader can check —
§13.9 names each runbook with its `docs/runbooks/` prefix, §13.6's alert rows
name it bare in the Runbook column, and both sets must equal the directory
but for the runbooks the next paragraph names.

**`removed-runbooks.txt` exists only in a tree a service was removed from.**
[`tools/remove-service`](../../tools/remove-service/README.md) writes there each runbook it deleted, because it edits no
chapter. Check 9 lets the chapter go on naming those, and refuses a line for a runbook that is on disk or that the
chapter names no longer. In such a tree check 8 also passes a `src/Services` that holds `.gitkeep` alone.

**The pairing is not one-to-one and this check does not require it to be.**
§13.8's ownership split makes error rate two rules over one procedure, declared
with its reason in `SHARED_RUNBOOKS`.
That is why the chapter's *conditions* and the rule files' *alerts* are counted
by nobody here — only paired.

**Check 8 exists because checks 4 and 5 are about metric *names* and cannot see
a service missing from a series.** The four loaded outbox alerts group `by
(service_name)`; a service that runs a dispatcher and publishes no gauges is
"covered" by four alerts that can never fire for it. The exemption list is
empty, because §4.5's template registers the gauges and the scaffold renders
them into every new publishing service (§13.6); a service lands on it only
with a reason written down, and the check fails in **both** directions: a new
unexempted service, and a stale exemption for one that no longer needs it.
**Which services owe a dispatcher is read from the tree**: one with a Domain
project raises the events §9.4's outbox carries, and one with none — §4.1's
pure consumer — publishes nothing, so it hosts no dispatcher and is owed no
gauges. Both directions fail here too.

**Checks 4, 5 and 6 read C# with comments removed first, and the direction of
that failure is why.** The instrument scan is a regex over source, so a
commented-out `CreateCounter(…)` was counted as a live publisher — which meant
check 4 could certify a loaded alert whose instrument does not exist at
runtime, the one silent gap this gate exists to close. Measured before it was
fixed: block-commenting Ordering's `outbox.oldest.age` gauge left the gate
reporting **OK** with two loaded alerts and two dashboard panels reading a
metric nothing published.

Only comments are removed. An instrument's name is a string literal, so
blanking strings as well would find nothing at all — and a `//` inside a string
is not a comment, which the gate's own probe asserts in both directions.

**An instrument the scan cannot read is a failure, not a skip.** A `Create`
call whose name is not its first argument, as a string literal, is counted
and refused, since it would otherwise vanish from checks 4, 5 and 6; and a
unit passed by position, or as anything but a string literal, is refused,
since it would read as none and check 4 would pass a series the exporter
suffixes. Arguments are read at the top level, so a string inside `tags:` or
an observable's callback is not mistaken for one.

**What it does not do.** It reaches no Prometheus, no Grafana and no cluster,
and it does **not** check that a rules file is valid to Prometheus. The Compose
smoke does, for `platform-alerts.yaml` alone:
[`compose.yml`](../../.github/workflows/compose.yml) loads it into the image's
Prometheus and fails unless the loaded alerting-rule count is the file's. It
does not evaluate C# preprocessor conditionals either:
a `Create` call inside `#if false` would still count as published, because
excluding one means implementing defined symbols, `#elif` and nesting — a
compiler rather than a scanner. `src/` contains no `#if` today. Named here as
not covered rather than implied, on `deploy/helm/smoke.sh`'s terms.

## One correlation id

`dashboards/correlation.json` takes one value, the correlation id a response
or a problem body quoted, and is how a deployed environment follows that
request. Its panels follow what carries the id
([§13.10](../../docs/backend-architecture/13-observability.md#1310-what-a-host-built-on-the-building-blocks-is-observed-for)):

| Panel | What it reads |
|---|---|
| Log lines carrying the id | Each host's lines written inside `UseCorrelationId`'s scope |
| Traces of the id | The trace ids on those lines, each linking to its spans and to every line of the trace |
| The trace the id names | The spans, for an id a host minted, which is the trace id ([§10.4](../../docs/backend-architecture/10-api-gateway.md#104-correlation)) |
| Log lines of that trace | The same, by trace id, so a consumer's lines are among them |

**An id a caller supplied is on no span**, so the last two panels have
nothing to read for it, and Grafana marks the trace panel as failed. Follow a
trace id from the second panel instead. A request that wrote no log line
leaves no row there, and a callback from an outside system is a new request,
joined by the reference it carries rather than by this id.

**What the environment has to hold.** A Loki fed over OTLP, so that the host
is the `service_name` label and `CorrelationId` and `trace_id` are structured
metadata under those names, and a Tempo, each a Grafana data source. The two
data source variables are hidden, so that the id is the one thing a reader
sets; where there are several of a kind, `var-loki` or `var-tempo` in the
address picks one. The two links open Grafana's Explore, so a reader needs
access to it. A trace a deployment's sampler dropped has log lines and no
spans.

## Why there are two rule files

Some of §13.6's alerts read an instrument this platform does not publish
yet. Loading them would be the exact defect that chapter spends a callout on:

> Two of the alerts in this document were written against signals that did not
> exist, and both looked correct: the dashboard is empty either way, whether the
> system is healthy or the metric was never published.

A rule that cannot fire is not a weak alert, it is a silent one — and silence
reads as health. So they sit in `awaiting-signal.yaml`, unloaded and visible,
and each names the instrument it is waiting for:

| Alert | Owed |
|---|---|
| `OrdersAwaitingReview` | a gauge over `ordering.OrderReviews` |
| `CacheHitRatioCollapse` | an instrument — see below |

**Check 5 is what keeps that list honest.** It asserts the metrics named there
are published by *nothing*, so the day somebody ships one of these instruments
the gate goes red and names the rule to move. An "awaiting signal" list that
nothing re-checks would quietly become a list of alerts nobody ever turned on.

**The cache row is the one check 5 cannot keep honest, and that is a measured
residual rather than an oversight.** `Microsoft.Extensions.Caching.Hybrid`, at
the version the rule's comment in `awaiting-signal.yaml` records as read,
references `System.Diagnostics.Tracing` and not `System.Diagnostics.Metrics` —
it reports through `HybridCacheEventSource` with
`PollingCounter`, so there is **no `Meter`** behind the name §13.2 registers,
and wiring Redis would not change that. An earlier version of this gate treated
a call to `AddRedisConnections` as the signal arriving; that was written, tested
red and removed, because it would have gone red on a consumer while the alert
stayed silent — moving a rule into the loaded file where it cannot fire.
**That removal is now load-bearing rather than hypothetical**: §8.5's PR gave
`AddRedisConnections` its first callers, so the gate that was removed would have
fired on this branch and turned an alert with no signal on.

What the row is owed is an instrument: a bridge written here, which check 5
would see, or a package that publishes a meter — **which no gate in this
repository can observe**. The metric names in the rule are what such a bridge
would plausibly export, not names read off a running system.

**Neither file's rule count is written down here on purpose.** The table above
names each by alert, so it evidences itself and cannot drift silently; a
bare "eight loaded" would be a number nothing recomputes, and the first rule
that moves between the files would make it wrong. `CLAUDE.md` makes the same
argument about its own line count.

Every runbook exists either way — §13.9 asks for the procedure to be
written *when the alert is created*, not when it first fires.

## Metric names

Expressions use the OpenTelemetry-to-Prometheus spelling, not the C# one: dots
become underscores and a UCUM unit becomes a suffix. So `outbox.oldest.age`
with unit `s` is `outbox_oldest_age_seconds`, while the annotation unit
`{message}` is dropped and `outbox.pending.count` stays `outbox_pending_count`.

`check.py` applies the same transformation when matching an expression against
the instruments declared in C#, which is what stops the two spellings drifting
apart in silence.

**`service_name` assumes the collector promotes the `service.name` resource
attribute to a label.** That is a collector-config decision rather than
something this repository can assert, and it is stated rather than assumed:
without the promotion, every `by (service_name)` groups everything into one
series and the per-service alerts stop discriminating.

**In the composite form the label still names the host.** Where every host
runs in one process
([ADR-226](../../docs/backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)),
each exports the meters its own factory made under its own `service.name`
([ADR-230](../../docs/backend-architecture/adr/ADR-230-in-the-composite-host-one-provider-owns-every-span-and-each-meter-no-hosts-factory-made-adding-to-adr-226.md)).
Every rule and metric panel here, and each query of the SLO run, selects by
service only such a series, or selects by none, as the queue and migration
rules do, and none selects a span, so they read in that form what they read in
the baseline. The correlation-id dashboard chooses no host in either form: its
log lines are each host's own and it reads a trace by id. **The stress summary
is the exception, and what it names by service is the baseline's alone**:
`stress/summarise.mjs` groups MassTransit's receive counter and the
runtime's thread-pool and GC readings by service, and those two meters are
the process's there, under the composite host's one name, so its consumer
map and its two rankings name one service. A trace names its hosts in both
forms
([ADR-237](../../docs/backend-architecture/adr/ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)).

## Loading them

**Locally, they are loaded at start.** §14.1's `grafana` service mounts
`platform-alerts.yaml` into the Prometheus its image bundles and provisions
the dashboards into a *Platform* folder; `deploy/compose/README.md` gives the
read that lists what it loaded, and the Compose smoke holds the loaded rule
count to this file's. **`awaiting-signal.yaml` is deliberately not mounted**:
its rules read instruments that do not exist, which is why it is a second
file at all.

No deployed environment's Prometheus or Grafana is deployed by this
repository — §15.3's charts cover the platform's own workloads and nothing
else. How a deployed Prometheus loads these files (a `PrometheusRule`, a
ConfigMap, a mounted image) is a decision for whoever owns the observability
stack, and no chapter has taken it. What this directory guarantees is that the
content is reviewed, versioned and internally consistent.

### From another repository

CI publishes `platform-alerts.yaml` and the dashboards as an image that holds
files and runs nothing, `ghcr.io/<owner>/<repository>/observability-rules`
([ADR-279](../../docs/backend-architecture/adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).

**Which building blocks a version expects is the version itself.** The image's
tag is the version of the `Blueprint.Common.*` packages its rules were checked
with, so a stack pins the tag its services pin the packages at, and the two move
together. Under any other pairing a rule can read a series that the blocks do
not publish, and such a rule does not fail, it stays silent. An image pulled by
digest or by `main` carries the same version in a label:

```bash
docker pull <image>
docker image inspect <image> \
  --format '{{ index .Config.Labels "org.opencontainers.image.version" }}'
```

In Compose the image is mounted as a directory, with no copy of a file:

```yaml
services:
  prometheus:
    volumes:
      - type: image
        source: ghcr.io/<owner>/<repository>/observability-rules:<version>
        target: /etc/platform
```

Prometheus' `rule_files` then names `/etc/platform/alerts/platform-alerts.yaml`,
and a Grafana with the same mount takes `/etc/platform/dashboards` as the `path`
of a file provider, as
[`dashboards.yaml`](../compose/grafana/dashboards.yaml) does. Where a stack
cannot mount an image, `COPY --from=<image> / /etc/platform/` in its own
Dockerfile takes the files out.

What the rules need of a host and a collector is
[§13.10](../../docs/backend-architecture/13-observability.md#1310-what-a-host-built-on-the-building-blocks-is-observed-for)'s.
`runbook_url` is a path in this repository, at the commit the image's
`org.opencontainers.image.revision` label names.

## The SLO run

```bash
# From the runner's masked environment, never `-e`: that puts the real value in
# k6's process arguments and CI logs the command line. k6 reads system
# environment variables through __ENV by default, so no flag is needed.
export CLIENT_SECRET="$SLO_RUN_CLIENT_SECRET"

k6 run \
  -e BASE_URL=https://staging.example.com \
  -e PROM_URL=http://prometheus.observability:9090 \
  -e TOKEN_URL=https://id.staging.example.com/realms/commerce/protocol/openid-connect/token \
  -e CLIENT_ID=slo-run \
  -e SLO_PRODUCT_ID=... \
  -e SLO_CURRENCY=... \
  deploy/observability/slo/slo.js
```

It is the first real gate after the staging deploy (§15.1), and it is **not** a
smoke test — §15.1 declines to have one, because a gate nobody has defined is a
gate that gets configured to pass.

k6 drives the traffic and Prometheus adjudicates: k6's own thresholds are a
coarse guard, because a client's wall-clock includes the edge, TLS and the
network, while §13.7's command and query rows read `request.duration`, which is
dispatcher entry to result. The authoritative assertions are in `teardown()`,
one per §13.7 row this run's own traffic can actually produce.

**One of §13.7's seven rows is not evaluated**, and it is named in
`teardown()` rather than quietly dropped: availability, because a three-minute
run cannot compute a monthly objective. Asserting it would fail every run on a
healthy platform, which is how a gate gets switched off. Event end-to-end is
asserted over the two events the run's own orders publish, `OrderPlaced` and
`OrderConfirmed`, as the request rows are scoped to their request types.

**The run must reach the happy path, and two checks hold that.** `placeOrder`
asserts only the synchronous answer, and the stock reservation fails later, in
the saga, so a product without stock leaves every check green while every order
is cancelled `out_of_stock` ([#993](https://github.com/alexander-shamray/blueprint-backend/issues/993)).
`setup()` reads the product's stock through the gateway, which needs the
`inventory:admin` permission on the SLO client, and refuses a product with
fewer available than the run places (540). `teardown()` waits up to 50 seconds
(`SETTLE_ATTEMPTS` and `SETTLE_SLEEP_SECONDS`) for the tail of the saga, then
fails the run when fewer than 90% of the orders `orders.placed` counted ended
confirmed (`orders.fulfilment.duration`). Both decisions are `slo/gate.js`,
tested by `slo/gate.test.js`.

**An absent series fails the run, for every row it asserts.** It is not treated
as "no problem observed", for the reason the two rule files exist.

**Run it against a quiescent target, and treat that as a precondition rather
than a preference.** `teardown()` reads the *server's* histograms, which have no
way to tell this run's requests from anyone else's: the queries are scoped to
the exact request types the scenarios drive, and concurrent traffic of those
same types still lands in the same series. Enough fast ambient load dilutes a
regression the run generated. Fencing it would need a run identifier on the
server metric, and §13.3's cardinality rule rules that out — so the isolation
has to come from the environment. A staging deployment nobody else is driving
is what makes the authoritative half of this gate mean anything.

**Availability (99.9% monthly) is deliberately not evaluated.** A three-minute
run cannot; `http_req_failed` bounds the error rate *during the run*, which is a
much weaker claim, and the run says so rather than reporting a pass.

**The two overdue gauges are recorded, never asserted.** `teardown()` prints
`shipping.shipments.overdue` and `notifications.overdue` once the run has
settled, because [ADR-063](../../docs/backend-architecture/adr/ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md)
waits on a baseline under load for both and this run is the only load the
platform has. No rule pages on either yet, so there is no limit to fail the
run on, and an absent series or a refused read is printed rather than failed.

### Running it locally

This repository has no staging, so the run has only been made against the
Compose stack on a developer machine. **That number is a local run, never a
staging baseline** ([§13.7](../../docs/backend-architecture/13-observability.md)
says why), and a result is reported with the machine's processor, memory and
operating system, the Docker engine's limits, the commit and the k6 version.
k6 is a machine tool like Docker: install it with `winget install k6 --source
winget`, or `choco install k6`, and add it to no manifest.

The blocks run in order in one Git Bash shell from the repository root, with
nothing to fill in, and running them all again is safe: each one finds what an
earlier run left and reuses it. `MSYS_NO_PATHCONV=1` stops Git Bash rewriting
the `/opt/...` paths the containers are handed.

**1. Reach Prometheus through Grafana.** The `grafana` service runs
grafana/otel-lgtm, whose bundled Prometheus listens on 9090 inside the
container and is published nowhere. Grafana's datasource proxy reaches it with
no login, the image's default, so `PROM_URL` is the proxy's route and `slo.js`
appends `/api/v1/query` to it, as `tools/game-day` reads alerts. No overlay
publishes 9090: one would recreate `grafana`, and with no data volume its
Prometheus would start empty. Bring the stack up with `--build`, since the
services are built from source and the result is reported with this commit,
and let it idle a minute, so the outbox and overdue gauges `teardown()` reads,
which the services and workers export on a timer, have reported once; the
run's own traffic makes the other series:

```bash
export MSYS_NO_PATHCONV=1
docker compose -f deploy/compose/docker-compose.yml up -d --build --wait
curl -fsS http://localhost:3000/api/datasources/proxy/uid/prometheus/-/ready \
    && echo 'prometheus ready: yes' || echo 'prometheus ready: no'
```

**2. Create the SLO client at runtime, once.** The Compose realm has no client
with `orders:write` and a GUID `sub`, which `slo.js`'s header states as an
obligation, and whether the realm should carry one is not decided here. The
`commerce-api` client scope already maps a client's `commerce-api` roles into
the `permission` claim, so a service account holding the roles is enough. The
list of default scopes names `basic` as well: naming the list replaces the
realm's, and `basic` carries the mapper that writes `sub`, which step 3 checks.
The block reads the client before creating it, grants both roles either way,
since granting a held role changes nothing, and exports the secret for step 5:

```bash
kcadm="docker exec commerce-keycloak-1 /opt/keycloak/bin/kcadm.sh"
$kcadm config credentials --server http://localhost:8080 --realm master \
    --user admin --password admin
id=$($kcadm get clients -r commerce -q clientId=slo-run --fields id --format csv --noquotes | tr -d '\r')
[ -n "$id" ] || id=$($kcadm create clients -r commerce -i -s clientId=slo-run -s enabled=true \
    -s publicClient=false -s serviceAccountsEnabled=true \
    -s standardFlowEnabled=false -s directAccessGrantsEnabled=false \
    -s 'defaultClientScopes=["basic","commerce-api"]' | tr -d '\r')
for role in orders:write inventory:admin; do
    $kcadm add-roles -r commerce --uusername service-account-slo-run \
        --cclientid commerce-api --rolename "$role"
done
export CLIENT_SECRET=$($kcadm get "clients/$id/client-secret" -r commerce \
    --fields value --format csv --noquotes | tr -d '\r')
```

Keycloak runs `start-dev` with no volume, so its database lives in its
container: a `down`, or an `up` that recreates `keycloak`, loses the client,
and this block makes it again with a new secret.

**3. Check the token before loading anything.** Request it from
`localhost:8080`, the host the gateway's authority accepts. The check prints
`token check: pass` and exits 0 when `permission` holds both roles, `sub` is a
GUID and `iss` is `http://localhost:8080/realms/commerce`, and `fail` with
exit 1 otherwise:

```bash
token=$(curl -fsS http://localhost:8080/realms/commerce/protocol/openid-connect/token \
    -d grant_type=client_credentials -d client_id=slo-run --data-urlencode client_secret="$CLIENT_SECRET" \
    | sed -n 's/.*"access_token":"\([^"]*\)".*/\1/p')
echo "$token" | py -3.14 -c '
import base64, json, sys, uuid
try:
    part = sys.stdin.read().strip().split(".")[1]
    claims = json.loads(base64.urlsafe_b64decode(part + "=" * (-len(part) % 4)))
except (IndexError, ValueError):
    claims = {}
perm, sub, iss = claims.get("permission", []), str(claims.get("sub", "")), claims.get("iss", "")
try:
    guid = bool(uuid.UUID(sub))
except ValueError:
    guid = False
ok = {"orders:write", "inventory:admin"} <= set(perm) and guid and iss == "http://localhost:8080/realms/commerce"
print("permission:", ",".join(perm), "| sub:", sub, "| iss:", iss)
print("token check:", "pass" if ok else "fail")
sys.exit(0 if ok else 1)'
```

**4. Choose the product and the currency.** The scenario orders one product in
one currency, and without a matching row in `ordering.ProductPrices` every
order is a 422 (§6.6). The read names no id. It takes the first seeded
product, from the `5eed0000-` ids
[`deploy/compose/README.md`](../compose/README.md#seeded-products)'s table
owns, that Ordering holds as available. Its price must end in none of the
pence the payment simulator scripts
([`psp-simulator/README.md`](../compose/psp-simulator/README.md)), because
one may cancel the order or leave it waiting. The currency comes from the same row, so a
change to the seed moves both. `none` means Ordering has received no usable
product yet. The password is read inside the container, as its healthcheck
reads it, so the command carries none:

```bash
row=$(docker exec commerce-sql-1 sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec "$@"' sh \
    /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d Ordering -h -1 -W -s , \
    -Q "SET NOCOUNT ON; SELECT TOP 1 LOWER(CONVERT(char(36), ProductId)), Currency FROM ordering.ProductPrices
        WHERE IsAvailable = 1 AND CONVERT(char(36), ProductId) LIKE '5EED0000-%'
        AND CAST(ROUND(Amount * 100, 0) AS bigint) % 100 NOT BETWEEN 1 AND 9 ORDER BY CONVERT(char(36), ProductId)" \
    | tr -d '\r')
IFS=, read -r product currency <<< "$row"
echo "product: ${product:-none}, currency: ${currency:-none}"
```

**4a. Restock the product.** The run places 540 single-unit orders and
`setup()` refuses a product with fewer available. The SLO client holds
`inventory:admin`, so its token sets an absolute count, and a repeat sets the
same one; `available` is that count less what earlier runs still reserve:

```bash
curl -fsS -X PUT "http://localhost:5000/api/v1/inventory/stock/$product" \
    -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{"onHand": 100000}'
curl -fsS "http://localhost:5000/api/v1/inventory/stock/$product" -H "Authorization: Bearer $token"
```

**5. Run it.** `BASE_URL` is the gateway on 5000, never a service port. The
secret reaches k6 through the environment step 2 exported, never `-e`. The run
takes three to four minutes: about 190 seconds of load, because the orders
start ten seconds in, then `teardown()` waits up to 50 seconds for the saga's
tail before it asks Prometheus:

```bash
k6 run \
  -e BASE_URL=http://localhost:5000 \
  -e PROM_URL=http://localhost:3000/api/datasources/proxy/uid/prometheus \
  -e TOKEN_URL=http://localhost:8080/realms/commerce/protocol/openid-connect/token \
  -e CLIENT_ID=slo-run \
  -e SLO_PRODUCT_ID="$product" \
  -e SLO_CURRENCY="$currency" \
  deploy/observability/slo/slo.js
echo "k6 exit: $?"
```

**The exit code is the verdict.** 0 is a pass: every threshold met and
`teardown()` silent but for its `SLO run: not evaluated` and `SLO run:
recorded, not asserted` lines. 99 is a k6 threshold crossed, with `teardown()`
passing. 107 is a `fail()`: from `teardown()`, `SLO run failed:` and one line
per breached row; from `setup()`, the configuration or stock refusal, with no
load driven. It wins over 99 when both happen. 105 is an interrupt: on Ctrl+C
k6 stops the load and still runs `teardown()` over the shortened window, but
does not report its verdict, so an interrupted run is neither a pass nor a
fail.

**Nothing has to be undone afterwards.** The client stays in the running realm
for the next run, the product keeps its count, and the orders a run placed,
an interrupted one's included, go on through the saga with their stock
reserved; the next run's step 4a sets the count again.

**A run does leave a backlog, so wait for it to clear before the next.** It
places orders faster than one `shipping-worker` books them or one
`notifications-worker` sends their notices, so both are still working through
them long after k6 exits: on one machine a run left about 45 minutes of
bookings ([#1130](https://github.com/alexander-shamray/blueprint-backend/issues/1130)),
and a second run inside that window adds to the same queue. That run starts
on a target that is not quiescent, and its recorded readings include the
first run's backlog. Wait until both gauges are back near zero:

```bash
for gauge in shipping_shipments_overdue_seconds notifications_overdue_seconds; do
  curl -fsS -G http://localhost:3000/api/datasources/proxy/uid/prometheus/api/v1/query \
    --data-urlencode "query=max($gauge)"
  echo
done
```

A failed run is a finding, not a reason to loosen anything: thresholds, rate
budgets and checks stay as they are. A defect in `slo.js` is fixed; a defect in
the platform is filed, and the output goes in the pull request either way.

## The stress run

`stress/stress.js` answers a different question from the SLO run: not whether
latency regressed, but which part of the platform gives out first when
hundreds of people use it at once, and at roughly what load. Distinct
signed-in users walk the domain's typical journey through the gateway, and
their number rises in steps. Each step is measured, and the first step at
which the platform degrades is the knee.

**It reports and never gates.** No threshold is an SLO. It asserts nothing,
and it stops early by one of two rules, which `STRESS_STOP` chooses, because
the steps past a clear break measure nothing new and, driven far enough,
take every service down at once, so the first cannot be told:

- `knee`, the default, ends the run at the end of the first hold whose
  figures cross the knee below, so that step is measured whole and nothing
  past it runs. `stress.js`'s `judge` scenario wakes at each hold's end,
  reads the step's client figures from k6's own REST API and the backlog
  from Prometheus at the hold's middle and end, and holds them against the
  step before with `stress/report.js`'s `crossings()`, the function
  `summarise.mjs`'s knee calls afterwards. A request still in flight when
  the hold ends is in the summary's figures and not the judge's.
- `errors` drives on until a step's requests have failed at more than
  `STRESS_ABORT_ERROR_RATE`, whose default `stress.js` sets, over its hold,
  to see what falls over rather than what slows down. The judge applies it
  at the hold's end too, and k6's next threshold check, within a few
  seconds, ends the run.

`setup()` refuses a run whose judge cannot read k6's REST API, and a knee run
that cannot read Prometheus.

It runs on a developer's machine against the Compose
stack. Its numbers describe that machine as much as the platform, so a result
is relative: which service, queue or table gives out first. It is never a
capacity figure for production, and
[§13.7](../../docs/backend-architecture/13-observability.md)'s point that a
local run is an order of magnitude for that machine at that commit, and not a
staging baseline, holds here too.

**It runs only with the stress override.**
`deploy/compose/docker-compose.stress.yml` raises the gateway's budgets and
stops the workers pacing themselves to the carrier, the relay and the push
providers ([ADR-157](../../docs/backend-architecture/adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)).
Every k6 client shares one address, so against the baseline stack the
`anonymous` window refuses every request past
`GatewayRateLimitOptions.AnonymousPermitLimit` a minute, and the run measures
only the limiter. The simulators answer at once, so the workers'
pacing models a capacity the run has no reason to measure. With both lifted,
what gives out first is the software itself or the host's resources, and the
resource readings tell those two apart. It also samples every host's traces,
since nothing the run reads comes from a trace and tracing every request made
the trace store the observer's largest cost
([ADR-160](../../docs/backend-architecture/adr/ADR-160-the-stress-override-samples-traces-parent-based-1533.md)),
and holds the LGTM container and the collector to a part of the machine, so
the observer's CPU does not bring the generator's limit nearer
([ADR-162](../../docs/backend-architecture/adr/ADR-162-the-stress-override-bounds-the-observer-and-the-collector-sheds-within-its-bound-1534.md)).
At its cap the LGTM container is named among the services that gave up, since
its CPU is read against its own limit. The override also carries the run's
k6, as its `k6` service under the `stress-run` profile, which `up` never
starts: on the Compose network its requests reach the gateway by name rather
than through Docker Desktop's port forward, its version is the image's, and
its CPU is read beside the services'. It frees little of the machine, so a
run on one machine still ends on the generator at its first step
([ADR-170](../../docs/backend-architecture/adr/ADR-170-the-stress-runs-generator-runs-on-the-compose-network-1582.md)),
and *Running it from a second machine* below moves k6 off it.
Its container is read like any other and never named among the services
that gave up, by `stress/report.js`'s `GENERATOR_SERVICE`. The SLO run never
uses the override.

**The users.** `setup()` makes a `stress-run` client and one user per VU at
the highest step, `stress-0001` upwards, through Keycloak's admin API, as the
SLO client is made at runtime and never in `realm-export.json`. It gives each
user a fresh password for the run, held in memory and never written, and
grants `orders:write`. Before it sets the passwords it lowers the realm's
password hash to `stress/keycloak.js`'s `CHEAP_HASH`, and `teardown()` puts
the realm's own policy back: at Keycloak's default argon2 hash, the ramp's
thousands of first sign-ins held it at four cores and more. Each VU signs in
once and refreshes its token before it lapses. Keycloak's calls are reported
as their own operation, `token`, and left out of the journey's figures. A
Keycloak user's id is a GUID, which is the `sub` an order's owner is bound
from. The client's service account holds `inventory:admin`, and `setup()`
uses it to restock a product that cannot cover its share of every order the
staircase could place.

**The journey.** Each iteration is one visit: the anonymous product listing,
up to `PRODUCT_VIEWS_MAX` product pages, the saved address (saved on a first
visit), a checkout quote, and in an `ORDER_SHARE` of visits an order followed
by *my orders* through the BFF. Users pause between `THINK_MIN_SECONDS` and
`THINK_MAX_SECONDS` between steps. Each is a constant at the top of
`stress.js`, with the reason for its value.
Orders are spread evenly over every product `STRESS_PRODUCTS` names, which
loads the saga and the queues; naming a single id there is the hot-row
variant, which loads Inventory's reservation of that one row instead. No
product in the default run is hotter than the rest.

**The staircase.** `STRESS_PROFILE` names a level, one of `steps.js`'s
`LEVELS` (`low`, `medium`, `high` and `xhigh`), each starting where the one
below ends, reached by `LEVEL_RAMP_SECONDS` ramps and held for
`LEVEL_HOLD_SECONDS`. Every level keeps doubling past its last step while the
next stays within `STRESS_MAX_USERS`, whose default is `DEFAULT_MAX_USERS`,
so a level that holds throughout ends on the cap. A cap below a level's own
steps drops them, and one that leaves a level a single step refuses it, since
the knee compares each step with the one before; `xhigh` therefore needs the
cap raised. Unset, the staircase is `DEFAULT_STEPS`, with
`DEFAULT_RAMP_SECONDS` ramps and `DEFAULT_HOLD_SECONDS` holds.
`STRESS_STEPS` replaces either as written, is never doubled, and makes the
run's level `custom`, and `STRESS_RAMP_SECONDS` and `STRESS_HOLD_SECONDS`
override the ramps and holds; a staircase above the cap is refused. A
step is measured over its hold alone, since a ramp mixes two loads. A hold
shorter than `report.js`'s `MINIMUM_RANGE_SECONDS` is read over that span,
reaching into its ramp, because the services export their meters once a
minute and a rate needs two exports.

**The warm-up.** `STRESS_WARMUP_SECONDS`, unset by default, holds the first
step's VUs for that long before the staircase's first ramp, and is measured
as no step, nor judged by the stop rule. On fresh volumes the default
staircase and the levels end before any row passes Ordering's
`SagaInboxCleanupService.DuplicateDetectionWindow`, so that cleanup has
nothing to delete, where a deployment's always has: a warm-up longer than
the window measures the steps with it at work. `RetentionPolicy`'s windows
are days, which no warm-up reaches. The stock `setup()` sets covers the
warm-up's orders too.

**What each step records.** From k6: p50, p95, p99 and max per operation,
and per step the request rate and the failures, split into 429s, other 4xx,
5xx, timeouts and refused connections, and the p95 of the journey requests'
`blocked`, `connecting` and `waiting` timings: connection setup, which the
journey's figures leave out, and the wait for a first byte, which they hold.
From Prometheus, read through Grafana as the SLO run reads it and evaluated
at the step's end: the gateway's own p95 from `http.server.request.duration`,
the slowest request types' `request.duration`, the oldest outbox row per
service, the deepest queues, each work queue's depth at the hold's middle and
end beside its acknowledgements a second and its mean count in flight, which
split a growing queue into arrival and handling, the consumed queues with the
lowest consumer utilisation, the `_error` queues, `messaging.delivery.lag`
overall and for the BFF's consumers (the BFF's read model is their
projection, so that lag is its staleness),
`orders.fulfilment.duration` and the share of orders confirmed, both overdue
gauges, and, from the runtime meter every service exports, the work waiting
for a thread-pool thread and the time collections paused it. From
`stress/sample.mjs`, every `INTERVAL_MS`: the machine's CPU as a share of
all its processors, each container's CPU and memory from
`docker stats`, where a CPU figure is a share of one core and passes 100 on
several, with its Compose service and CPU limit read at the start and again
for a container started since, as the k6 run's is, SQL Server's deadlocks
and lock, page-latch and log-flush waits, each platform database's page
latch on its `InboxMessages` primary key, by `stress/report.js`'s
`INBOX_LATCH`, and up to `LOCK_WAITS_READ` sessions waiting on a lock at
that moment, longest first, by its `LOCK_WAITS`: the waiting statement, the
lock's kind, mode and object or index, and the holding session's state and
statement, the one it runs now or, idle in its transaction, the last it
sent. The summary pairs them per step, most often seen first. A wait is seen
only while it lasts across a read, so the pairs name what the longer waits
stood behind, not what makes up the whole lock wait in the table; a step can
show a lock wait with no pair at all.
From the `judge`, the VUs k6 ran a second before each hold's end.
Nothing is added to the stack to read any of them. What could only be read by
adding a component is listed in the summary under *Not measured*.

**The statements** come from Query Store, which every platform database keeps
and which records each statement's CPU, duration and waits by category per
interval. Its interval is an hour unless set, longer than any hold, so
`stress/sample.mjs` sets each database's to `QUERY_STORE_INTERVAL_MINUTES`
as it starts, records the old one in `query-store.json` beside the run's
files first, and puts it back as it stops, whether k6 wrote its results, a
`stop` file appeared, or it was signalled. `stress/summarise.mjs` then reads
the whole intervals inside each hold: the `QUERY_STORE_TOP` statements across
every database that took longest, their CPU and largest waits, and every
statement's waits by category. An autocommit statement's log flush is its own
Tran Log IO; an explicit transaction's COMMIT is its own batch, which Query
Store gives to no statement, so its flush stays in the instance-wide log wait
above. A sampler killed outright leaves the interval at
`QUERY_STORE_INTERVAL_MINUTES`, and `query-store.json` names the value to put
back.

**The knee** is the first step at which one of three signals crosses:
requests failing at more than `ERROR_RATE_LIMIT`; the journey's p95 growing
by `P95_JUMP_RATIO` on the step before, and by more than `P95_JUMP_FLOOR_MS`;
or the oldest outbox row or the queued messages still growing by
`GROWTH_RATIO` over the second half of the hold. The thresholds are
`stress/report.js`'s constants, held by `stress/report.test.js`. Each signal
is read once a step, so the order in which two crossed within one step cannot
be seen, and the summary names every signal that crossed at the knee.

**Where a p95 jump sits** is named with it, by `stress/report.js`'s
`p95Where()`, so a knee the platform did not cause says so. Every journey
request passes the gateway, so a rise in k6's waiting that the gateway's own
p95 does not show, past `OUTSIDE_SHARE` of it, is the path from k6 to the
gateway's listener, as a port forward retrying a connection is, rather than
a service; a jump of which waiting carries no more than that share is placed
in sending or receiving. The journey's figure leaves k6's connection setup
out, so a jump is never placed there; a setup rise past `P95_JUMP_FLOOR_MS`
is noted beside it. P95s do not add, so the placing is evidence, not a
measurement of the path.

**The first to give up** is named at the step that stopped the run, the one
whose errors passed the abort rate under an `errors` stop and otherwise the
knee, by `stress/report.js`'s `firstToGiveUp()`. Each service's own figures
are held to the journey's rules: a request type's `request.duration` p95
against the step before, its 5xx share from ASP.NET Core's
`http.server.request.duration`, its outbox and the queues it consumes
growing over the hold, its `_error` queues gaining messages, its container's
CPU at `CONTAINER_CPU_LIMIT` of the cores it may use or its memory growing,
and SQL Server's deadlocks and its waits growing by `WAIT_JUMP_RATIO` on the
step before. A queue's service is its consumer by MassTransit's receive
meter, and a container's is its Compose service. The services that crossed
are listed furthest past their own threshold first, after any that refused
work outright, by an `_error` queue gaining messages or a deadlock, which
has no threshold to be a multiple of. One service's failure reaches its
callers' figures too, so the order is evidence, not a cause.

**Why it ended** is read by `stress/report.js`'s `ending()` at the first
step a stop rule flagged, since the judge flags a step after its hold and the
next step's hold can begin before the abort lands, and otherwise at
the last step that carried requests. At high counts the client can give out
first: a step at which k6 ran fewer VUs than it asked for, or, with k6 on the
machine the stack runs on, the machine's CPU stayed at `HOST_CPU_LIMIT` over
the hold, measured the workstation, and the run ended on the `generator`,
whatever stopped it. With k6 on a second machine, as `STRESS_GENERATOR`
records, that CPU is the platform's alone and only the VUs are read
([ADR-172](../../docs/backend-architecture/adr/ADR-172-the-stress-runs-generator-may-run-on-a-second-machine-1589-adding-to-adr-170.md)).
Otherwise it ended on the `knee` stop, the `errors`
abort, the `cap` at a level's top, or `held` at the top of a fixed staircase
whose every step held; `interrupted` is a run cut short with no rule firing,
and `not measured` one that ran no step.

**The output** goes to `artifacts/stress/<run>/`, which git ignores:
`raw.json` from k6, `samples.jsonl` and `query-store.json` from the sampler,
and `summary.json` and `summary.md` from `stress/summarise.mjs`. The summary
records the machine's processor, memory and operating system, Docker's
processors and memory, the commit of the checkout holding `summarise.mjs`
rather than of the shell's directory, and the override's k6 image, since a
local number means nothing without them.

### Running it

The blocks run in order in one Git Bash shell from the repository root, as
the SLO run's do. Node is the one the frontend already needs; `node --test`
runs the run's own suites.

**1. Bring the stack up with the override**, built from this commit, and let it
idle a minute, as the SLO run's step 1 does:

```bash
export MSYS_NO_PATHCONV=1
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.stress.yml \
    up -d --build --wait
```

**2. Choose the products.** Every seeded product Ordering holds as available,
in the first one's currency, whose price ends in none of the pence the payment
simulator scripts, as the SLO run's step 4 chooses one. The query is
`stress/products.sql`, which `stress/remote/stack.ps1` reads too:

```bash
rows=$(docker exec commerce-sql-1 sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec "$@"' sh \
    /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d Ordering -h -1 -W -s , \
    -Q "$(cat deploy/observability/stress/products.sql)" \
    | tr -d '\r')
currency=$(echo "$rows" | head -1 | cut -d, -f2)
products=$(echo "$rows" | grep ",$currency\$" | cut -d, -f1 | paste -sd, -)
echo "currency: ${currency:-none}, products: ${products:-none}"
```

**3. Run it, with the sampler beside it, then summarise.** k6 is the
override's `k6` service, which sets the gateway's, Keycloak's and
Prometheus's addresses on the Compose network. The admin password is §14.1's
local default and reaches k6 through the environment, which the service
passes on, never `-e`. `--address` turns on k6's REST API inside its
container, which the knee stop reads; a level, a stop rule or a cap is one
more `-e` line, such as `-e STRESS_PROFILE=medium`, `-e STRESS_STOP=errors`
or `-e STRESS_MAX_USERS=6400`. The sampler stops itself once k6 has written
its results; to stop it sooner, create `stop` in `$out` rather than kill it,
so it puts the Query Store interval back:

```bash
out=artifacts/stress/$(date +%Y%m%d-%H%M%S)
mkdir -p "$out"
node deploy/observability/stress/sample.mjs "$out" &
export KEYCLOAK_ADMIN_PASSWORD=admin
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.stress.yml \
  run --rm k6 run --address 127.0.0.1:6565 \
  -e STRESS_PRODUCTS="$products" \
  -e STRESS_CURRENCY="$currency" \
  -e STRESS_OUT="$out" \
  deploy/observability/stress/stress.js
echo "k6 exit: $?"
wait
node deploy/observability/stress/summarise.mjs "$out"
```

k6 exits 0 when no rule stopped the run; 108 when the knee stop did, which
`summary.md` marks `(knee stop)`; and 99 when a step's errors passed the abort
rate under `errors`, which `summary.md` marks `(past the abort rate)`. Either
stop ends the run unless it was the last step, though the next step's hold
may have begun when it lands. 107 is a refusal, of a
variable at start or from `setup()`, with no load driven. `summarise.mjs`
prints four machine-readable lines: `Knee:`; then `First to give up:`, each
service with what crossed and services apart by ` | `, as in
`First to give up: Ordering.Api: 5xx 3.2% | sql: 4 deadlocks`, or
`none named` when only the journey's figures moved; then `Ended:`, the reason
first and then the step, the level and the stop rule, as in
`Ended: knee at step 4 (800 VUs); level low, stop rule knee`; then
`Summary:` and the summary's path. `summary.json` and the top of
`summary.md` carry the first three.

**4. Go back to the normal profile** by bringing the stack up without the
override. Nothing else needs undoing, bar a password hash a failed `setup()`
left lowered, which *What a run leaves* below covers, and the Query Store
interval a sampler killed outright left at `QUERY_STORE_INTERVAL_MINUTES`,
whose old value its run's `query-store.json` names. Bringing the stack up
recreates the LGTM container, which empties Prometheus, so a summary is made
in step 3, before this:

```bash
docker compose -f deploy/compose/docker-compose.yml up -d --wait
```

**On the composite form** the run is the same with the files changed:
`docker-compose.composite.yml` in place of `docker-compose.yml` in step 1,
step 3 and step 4, and `docker-compose.composite.stress.yml` in place of
`docker-compose.stress.yml` in the first two
([ADR-242](../../docs/backend-architecture/adr/ADR-242-the-composite-form-has-a-stress-override-of-its-own-held-to-the-default-forms.md)).
The override gives each host the keys the default form's gives it, so the
two runs differ by the form and by Ordering's replicas, which that form does
not have. The sampler then reads one container for every host, and the
summary's runtime and broker figures are the process's, as *In the composite
form the label still names the host* above says.

**What a run leaves.** The `stress-run` client and its users stay in the
running realm until Keycloak's container is recreated, and the next run finds
them and resets their passwords. A run whose `setup()` failed after lowering
the hash leaves it lowered, since k6 runs no `teardown()` then; the next run
puts back, at its end, the realm's policy without the cheap hash, which for
`realm-export.json`'s realm, setting none, is its own. A user other than the
stress users who signs in during a run has their password re-hashed at the
cheap hash, and at the realm's own at their next sign-in after it. The orders
stay, owned by the users, and go on through the saga, and their bookings and
notices are still draining when k6 exits. Wait until
both overdue gauges are near zero, as the SLO run's last block reads them,
before the next run; after step 4 the workers drain at their paced rate again.

### Running it from a second machine

On one machine the run ends on the generator at its first step, since the
platform's own containers take most of the machine
([ADR-170](../../docs/backend-architecture/adr/ADR-170-the-stress-runs-generator-runs-on-the-compose-network-1582.md)).
With k6 on a second Windows machine on the same network, the stack's machine
is read as the platform's alone
([ADR-172](../../docs/backend-architecture/adr/ADR-172-the-stress-runs-generator-may-run-on-a-second-machine-1589-adding-to-adr-170.md)).
**A run from a second machine is a new baseline**, never compared with one
from a single machine: its requests cross the network and Docker Desktop's
port forward again.

**In short.** Machine 1 runs the stack, machine 2 runs k6 alone. Each
command runs from the root of that machine's checkout; the paragraphs below
say why each step is what it is.

| When | Machine | Run | What it does |
|---|---|---|---|
| Once, before the first run | 1 and 2 | `git switch main`, `git pull`; `w32tm /resync` as administrator | Both checkouts on one commit, both clocks agreeing |
| Each run, first | 1, as administrator | The first run on a commit: `pwsh -File deploy\observability\stress\remote\stack.ps1 -TrustNetwork`. Every later one, on images already built: `pwsh -File deploy\observability\stress\remote\stack.ps1 -TrustNetwork -NoBuild` | Brings the stack up on the LAN address, idles a minute, prints machine 2's command with machine 1's address and a fresh token, then waits |
| Each run, second | 2 | `pwsh -File deploy\observability\stress\remote\generator.ps1 -StackAddress <address> -Token <token> -Level <level> -MaxUsers <top>`, the address and token as machine 1 printed them, and `<top>` the level's own top step: 800 for `low`, 3200 for `medium`, 12800 for `high` | Opens the stack's ports to machine 2 alone, runs k6, hands `raw.json` back |
| Each run, last | 1 | Nothing: wait, then read Grafana and `artifacts/stress/<run>/summary.md` | Removes the firewall rules and writes the summary, whose `Ended:` line chooses the next run |
| Between runs | — | `Ended:` reads `cap`: the level held to its top, so run the next one, `low`, then `medium`, then `high`; after `high`, the series ends there. `knee` or `errors`: that run found the limit and the series ends. `generator`: machine 2 gave out first | *The staircase* above says why each level starts where the one below ends, and why a cap set to its top keeps a level from doubling into the next |
| Once, after the last run | 1, as administrator | `pwsh -File deploy\observability\stress\remote\stack.ps1 -Restore` | Every port back on loopback, then Docker's rules and the network's profile as they were |

A level without `-MaxUsers` keeps doubling to `DEFAULT_MAX_USERS` and so
covers the levels above it in one run; `setup()` makes one user for each VU
of the highest step before the first, which the cap also keeps short.

**What each machine needs.** The stack's machine is the one the blocks above
run on. The second needs Docker Desktop, Git with a checkout of the commit the
stack is built from, and PowerShell 7.3 or later. It runs k6 alone, from the
image the stress override pins, so its network matters more than its cores: a
wired one, since the knee reads the journey's p95. Both clocks must agree,
since the knee stop and the summary read Prometheus at k6's own instants;
with a remote generator `setup()` refuses a clock off by more than
`stress/report.js`'s `CLOCK_SKEW_LIMIT_MS`, whatever the stop rule.
`w32tm /resync`, from an administrator prompt, resynchronises one.

**Two scripts drive it**: `stress/remote/stack.ps1` on the stack's machine,
from an administrator PowerShell 7, and `stress/remote/generator.ps1` on the
second, each run from the root of its machine's checkout, since the paths
are the repository's. Each finds its own LAN address, the IPv4 address of
the interface holding the default route.

1. On the stack's machine:

   ```powershell
   pwsh -File deploy\observability\stress\remote\stack.ps1 -TrustNetwork
   ```

   It refuses any network but a Private one, a firewall that is off or
   admits inbound by default, and an enabled inbound rule on the Private
   profile naming Docker's programs: an allow would let the whole network
   in, a block would stop the generator. Docker Desktop's installer adds
   such rules, and Windows calls most home networks Public, so
   `-TrustNetwork` says the network is trusted: it makes a Public profile
   Private and disables Docker's inbound rules on the Private profile until
   `-Restore`, recording both in `artifacts/stress/remote-state.json`
   ([ADR-173](../../docs/backend-architecture/adr/ADR-173-the-stress-runs-trustnetwork-lifts-two-blocks-until-restore-1589-adding-to-adr-172.md)).
   Without it, either refuses the run. It brings the stack
   up with the stress override and
   `deploy/compose/docker-compose.stress-remote.yml`, which publishes the
   gateway, Keycloak and Grafana on the machine's LAN address beside
   loopback, idles a minute, and chooses the products by
   `stress/products.sql`. It opens only its results port, `ResultsPort` in
   `stress/remote/common.ps1`, to the subnet, and prints the second machine's
   command with the address and a one-time token. Every request on that port
   carries the token, so another machine on the subnet cannot claim the run.

2. On the second machine, from the root of its checkout:

   ```powershell
   pwsh -File deploy\observability\stress\remote\generator.ps1 -StackAddress <address> -Token <token>
   ```

   `-Level`, `-Stop`, `-MaxUsers`, `-Steps` and `-WarmUp` set
   `STRESS_PROFILE`, `STRESS_STOP`, `STRESS_MAX_USERS`, `STRESS_STEPS` and
   `STRESS_WARMUP_SECONDS`. It asks the stack's
   machine for the run, which opens the stack's three ports to that one
   address and starts the sampler. It refuses a
   checkout at another commit, runs k6 with `STRESS_GENERATOR=remote`, and
   hands `raw.json` back over the results port.

3. The stack's machine then removes its firewall rules, waits for the
   sampler, and runs `summarise.mjs`, as block 3 does. A run stopped with
   Ctrl+C on either machine removes the rules too: the second machine tells
   the stack's when it ends without `raw.json`.

`stack.ps1 -GeneratorAddress <address>` opens the ports to that address from
the start and refuses any other; `-NoBuild` reruns on the images already
built.

**Putting the ports back.** After a run the three ports are still bound to the
LAN address, with no firewall rule letting the network in, so Grafana still
shows the run. This is block 4 with the rules removed, and it checks that
every published port is on loopback again; it empties Prometheus as block 4
does:

```powershell
pwsh -File deploy\observability\stress\remote\stack.ps1 -Restore
```

Only once that check passes does it enable again the Docker rules
`-TrustNetwork` disabled, since one enabled while a port is still on the LAN
address would let the whole network in, and then give the network the
profile it had. A run that `-TrustNetwork` never touched has nothing recorded
to put back.
