# The game day

A runbook nobody has executed is fiction. This directory **causes** a runbook's
alert on the Compose stack, checks that the alert fires, and runs the
runbook's first step as written. #430 is the specification; this README owns
what the harness does and what a pass proves.

```bash
docker compose -f deploy/compose/docker-compose.yml up -d --wait
py -3.14 tools/game-day/game_day.py outbox-broker      # or any runbook --list shows a script for
py -3.14 tools/game-day/game_day.py --list             # a script, or why the runbook has none
py -3.14 tools/game-day/game_day.py outbox-broker --cause     # cause and leave
py -3.14 tools/game-day/game_day.py outbox-broker --restore   # put the stack back
cd tools/game-day && py -3.14 -m unittest              # the suite; needs no Docker
```

The game day names no Compose project, so it acts on the one Compose resolves
from the environment and the file: `commerce`, unless `COMPOSE_PROJECT_NAME`
says otherwise. To drill a stack raised as `docker compose -p <project>` (the
name `heavy_work.py take stack` prints), set that variable to `<project>` in
the shell that runs `game_day.py`, for `--restore` as well. Unset, the drill
does not find that stack, or acts on a `commerce` one left standing.

Stdlib Python, like `deploy/observability/check.py`. Exit 0 means the alert
was quiet before the cause, fired within its deadline, the first step worked,
and the restore settled. Anything else prints a `FINDING:` line, and **a finding
is the product**: each one is a defect in a rule, a step or a metric, and gets
its own issue. This tool records them and repairs none.

## What a pass proves, and what it does not

It proves one thing about a runbook on one host per service: a person who
follows the runbook's first step on this stack sees what the runbook says they
will. It is not a chaos suite and says nothing about a cluster. A step written
for a cluster (`kubectl`, `helm`) is run as its Compose equivalent, and the
script's header names the translation; a translated step is a finding to list,
not a failure.

## The pieces

| File | Owns |
|---|---|
| `harness.py` | Compose control (`stop`, `start`, `restart`, `pause`, `exec_sql`, `exec_redis`, `rabbitmqctl`, `logs`, `stats`, `host`, `limits`), a token and an order, alert state, labels and PromQL (`Alerts`), Loki (`Logs`), a service account's Keycloak grants (`Realm`, `Grant`), the request generator (`Traffic`), an unsigned delivery to Payments' notification ingress (`Ingress`), the broker as `dead-letter-operator` (`Broker`), `wait_until` and `Deadline` |
| `game_day.py` | The runner: quiet start, cause, wait, first step, restore, in that order, then the scenario's `NEXT` if it has one; `--cause` and `--restore`, the two halves apart; `--list --json`, the console's catalogue; and `--matrix`, the CI dispatch's plan |
| `scenarios/<runbook>.py` | One runbook, named for it with `-` as `_` |
| `runbook_coverage.py` | `NOT_ON_COMPOSE`, and the rules that hold every runbook to a script or a reason and every loaded rule to a script that causes it |
| `test_harness.py`, `test_refused_reads.py`, `test_sustained_traffic.py`, `test_broker_queues.py`, `test_payments.py`, `test_stuck_saga.py`, `test_standalone.py`, `test_coverage.py` | The suite, run in CI by `.github/workflows/game-day.yml` |

## The shape of a script

Every script is a module that follows this, and the coverage test holds it:

- A **header** with `Cause:`, `First step:` and `Restore:`, naming the alert.
  A cause forced through SQL says `Forced through SQL` and gives the organic
  route and its wall-clock time; a first step written for a cluster says
  `Translated`.
- `RUNBOOK`, `ALERT`, `DEADLINE` and `IMPACT`, and the calls `cause(world)`,
  `first_step(world) -> (ok, detail)`, `restore(world)` and
  `settled(world) -> (ok, observed)`. `SUSTAINED = True` where the cause has
  to stay alive to be one.

`restore` runs whatever the cause did, including when the cause raised
half-way, and must be safe to run twice. **It also finds what to undo in the
stack and not in the process**, because `--restore` is a process that caused
nothing: a module-level list of what `cause` sent is a restore that `--restore`
cannot run. A restore that does not settle is a finding, because the next
scenario would start poisoned by it.

A rule over a window (`increase(...[30m]) > 0`) stays true until the last
sample leaves it, which the cause's sum does not bound, so such a script names
`SETTLE`, a `Deadline` as long as the window, and the runner waits that long
for the restore instead. The coverage test holds `SETTLE` to the rule's window.
A restore that takes a grant away from the stack gives it back and reads it
back (`Grant.give_back`), because a restore assumed is the next scenario's
poison.

A runbook several rules share (`error-rate.md`, `queue-backlog.md`) is one
module with the second rule's phase as `NEXT`, an object with the same calls,
a third rule's as that one's `NEXT`, and the coverage test holds each to the
same rules. The runner runs a phase only after the one before it settled,
because a stack that did not settle would make it a finding about that one.

## The traffic loop

`ErrorRateGateway`, `ErrorRateService` and `Latency` are a ratio and a quantile
over requests served, so with none they have no series and never fire. A script
that needs them starts `world.traffic` in its `cause`, after which it waits for
the loop's requests to reach Prometheus (the quiet start of a rule that reads
requests), and the runner stops the loop after the settle and not before it:
an empty window is a quiet rule whether or not the cause went. It is a
fixture, not a load test; `deploy/observability/slo/slo.js` is §13.7's.

Each tick sends one request, alternating an anonymous `GET` of the catalog and
an authenticated cancel of an order id that does not exist (a 404 that reads
Ordering's database and writes nothing). **The rate is one request every 3
seconds, the lowest that keeps `Latency`'s window populated**: its p99
over 10 minutes reads its maximum when fewer than 100 observations stand under
it, 100 in 600 seconds is one for each route every 6 seconds, and two routes
sent alternately make 3. It sends 20 a minute against the gateway's 100 per
address and 300 per subject (§10.3), so the loop is never the 429s.
`ErrorRate`'s 15-minute window holds 150 for a service, the fewest its rule
divides by, and the ratio crosses 1% at two failures. A request a database holds
runs on its own thread, bounded at 40 out, and the client waits 45 seconds so
that a request held for a SQL command's 30 ends as the server's answer and not
as the loop hanging up.

## The broker account

`error-queue`, `skipped-queue` and the backlog half of `queue-backlog` cause
their alerts with messages on the broker, and their runbooks' first steps are
`tools/dead-letters` run as `dead-letter-operator`. That account ships with no
password on Compose (`deploy/compose/README.md`), so `harness.Broker` sets one
for the run through `rabbitmqctl`, on stdin, and its restore clears it, which
is the route the tool's README gives for the local stack. The causes publish as
that account too, through the Management API: its write grant covers every
endpoint's exchange, and `test_broker_queues.py` reads the grant from
`definitions.json` and fails if a cause sends somewhere it does not reach.
`payment-capture-failed` and `price-copy-late` publish the same way and run no
tool, so their causes clear the password themselves.

The runbooks' `kubectl port-forward` is the one translation: Compose publishes
15672 already. `DEAD_LETTERS_URL`, the tool's own variable, points both the
harness and the tool at a broker published elsewhere. The tool itself runs with
`--json`, under the interpreter that runs the script, and the password reaches
it through its environment, as the runbooks' `read -s` gives it, and never
through an argv.

## Cause and restore apart

A console that offers *Cause* and *Undo* runs the two halves as two commands.
No flag is still the full run above, unchanged.

| Command | Does | Does not |
|---|---|---|
| `RUNBOOK --cause` | The quiet start (the rule is loaded and `inactive`), then the cause, then exits. The stack stays broken | Wait for the alert, run the first step or restore |
| `RUNBOOK --cause --phase ALERT` | The same for the alert of a runbook's later rule (`ErrorRateService`, `QueueBacklogGrowing`, `QueueWithoutConsumer`); without it the first | |
| `RUNBOOK --restore` | Ends what `--cause` left running, then restores every phase, last first. Safe twice, and safe if `--cause` never ran | Wait for the alert to resolve |
| `--list --json` | Every runbook: its alerts, whether a script causes them, and for each phase its `impact`, `confirmation`, `sustained`, `fires_within_seconds` and `clears_within_seconds`; a runbook with no script carries its `reason` | |

Each ends on one line, `game day: cause OK in 0m05s` or `game day: restore
FAILED in 0m12s`, with a `FINDING:` line on stderr for each. Exit 0 is a pass,
1 a finding, 2 a refusal (no such script, no such phase, flags that do not go
together).

**`--restore` returns when the stack is back, not when the alert is.** A rule
over a window clears on its own time, which the full run waits for because the
next scenario cannot start on it. A console cannot hold a button for half an
hour, so `--restore` says each alert's state and, where the rule reads a
window, how long it takes (`clears_within_seconds`). The restore itself waits
only for what the stack needs, such as `sql` accepting a login.

**A cause that has to stay alive is held by a detached child.** A traffic loop
(`error-rate`, `latency`), a top-up of rows or messages (`outbox-growth`, the
backlog half of `queue-backlog`) and the lag half's rounds of pause and unpause
end with the process that runs them, so `--cause` starts
`game_day.py RUNBOOK --hold` detached, with its output in
`artifacts/game-day/<runbook>.log` and its pid beside it. The child writes
`<runbook>.status` as soon as `cause` returns or raises, or, for a scenario
that declares `LANDED_AFTER_SECONDS` (the lag half's cause is a loop of
rounds), after that long of neither; a finite cause such as `latency`'s
warm-up declares none, so it is told only by returning or raising. `--cause`
waits for that, up to `LANDING_SECONDS`. A cause that failed, or a child
that ended without saying, is a finding and exit 1; one that fails after the
report is in the log only. `--restore` ends
the child and its tree before it restores, and checks the pid is that
runbook's own `--hold` child first, because a pid file outlives a reboot and
the number may now be a person's own `game_day.py` run. The child ends by
itself at `HOLD_LIMIT_SECONDS`.

**What a restore cannot take back.** The stack's state returns; these stay:
the orders `outbox-broker`, `projection-lag`, `address-refused`,
`contact-refused` and the lag half of `queue-backlog` placed, which Ordering
and its consumers keep as any order; `contact-refused`'s stored contacts, which
are read from Keycloak again on the next send; `price-copy-late`'s two rows in
Ordering's inbox, which its retention purge deletes; the refusals
`payment-notifications-refused` was answered, which no row records; and the
alert's own window.
Every script has a restore that works from a fresh process, so none is hidden
from a console for want of one.

**Two restores read the stack to know what is owed.** `address-refused` and
`contact-refused` restart the worker when its grant was gone or the worker is
down, and leave it alone when the grant is held and the worker runs. A running
`web-bff` means the backlog half never stopped it, and the queue is not purged,
because the purge takes every message and a stack nobody broke has real ones.
`error-queue` and `skipped-queue` find
their messages by the envelope's `sourceAddress`, which only `Broker.publish`
sets, and leave the queue's others.

**Impact says what the cause costs, and the console asks accordingly.** It is
`IMPACT` in each phase, and `confirmation` in the catalogue:

| `impact` | `confirmation` | Meaning | Phases |
|---|---|---|---|
| `none` | none | Plants or sends synthetic rows and messages, removes them by id or by source | `error-queue`, `skipped-queue`, `outbox-abandoned`, `unscanned-shipment`, `unattributed-order`, `erasure-overdue`, `payment-pending`, `payment-review`, `payment-reconciliation-faults`, `payment-notifications-refused`, `payment-refund-overdue`, `payment-collection-overdue`, `payment-capture-failed`, `receipt-overdue`, `receipt-failed`, `stuck-saga` |
| `outage` | confirm | Stops, pauses or cuts a grant from something the rest of the stack uses | `outbox-broker`, `outbox-growth` (the broker); `projection-lag` (a table renamed); `address-refused` (a worker and a grant); `error-rate`, `latency` (`ordering-api`, `sql`); `price-copy-late` (`ordering-api`); `queue-backlog`'s lag half (`web-bff`) and its lost consumer (`shipping-worker`) |
| `data` | typed | Deletes or purges what the game day did not put there | `contact-refused` (every stored contact); `queue-backlog`'s backlog half (restore purges `bff-order-events`) |

`typed` is the confirmation `down -v` takes: the console asks for the runbook's
name before it runs the command. The suite fails a phase with no `impact`.

## Waits are predicates with deadlines

`wait_until` polls a predicate and fails naming the last thing it saw; there is
no sleep that stands in for a condition. A `Deadline` is a sum written out, as
`tests/Platform.IntegrationTests/Journey/Deadlines.cs` writes its own: the
rule's threshold (an age gauge needs that many seconds to cross it), plus its
`for:`, plus the export interval (60 seconds, the OpenTelemetry SDK's default,
which the suite fails on the day anything under `src/`, `deploy/compose/` or
`deploy/helm/` sets it), plus the evaluation interval (60 seconds), plus the
same interval again for reporting. The bundled Grafana image's Prometheus
configuration sets no `evaluation_interval`, which was read from the running
container, so the default applies. A rule with a `deriv(...[10m:])` half
adds one more term to its signal, `SUBQUERY_STEP_SECONDS`: a subquery with no
step steps at the evaluation interval, on timestamps aligned to it, so a
sample an instant selector already reads is seen by the subquery only at its
next aligned step, up to one interval later. Until then the derivative reads
flat and the `and` reads false. `OutboxGrowth` was still pending when its
780 seconds ran out on 2026-11-18 (#2155), the deadline that left this term
out; when its pending began was not measured, so the term bounds that run
rather than explains it. The coverage test holds every rule with a subquery,
of any range or step, to a signal of at least one step. The first runs, on
2026-10-10, fired `OutboxAbandonedRows` after 75 seconds of a 120-second
deadline, `OutboxLocalLaneStalled` after 128 of 150, and
`OutboxBrokerLaneStalled` after 209 and 226 of 240. The last is close to its
ceiling, which is what a sum of ceilings looks like when the cause lands on a
bad phase of both intervals.
`ErasureRequestsOverdue`, run on 2026-10-11, fired after 173 and 213 seconds
against an earlier deadline, whose 70-second signal waited for Privacy's sweep.
The gauge no longer needs the sweep, so that term is gone, and no run has yet
been timed against the shorter deadline. `ErrorQueueDepth` and
`SkippedQueueDepth`, run on 2026-10-11, each fired after 177 seconds of 240, and
`QueueBacklogGrowing` after 712 of 780.

**Reporting is a second evaluation.** Prometheus shows an alert one evaluation
after the one whose expression first read true: the rule's entry in
`/api/v1/rules` has no alert at that evaluation, and the next one lists it
`firing` with an `activeAt` back-dated to the earlier. `UnscannedShipments`,
a count that reads above zero the moment it is exported, fired 169, 172, 176
and 181 seconds after its row was planted, where the export and one evaluation
allow 125. The three terms above could not hold it, so `REPORT_LAG_SECONDS` is
the fourth and every deadline carries it; the runs above fit under it too,
`ErasureRequestsOverdue`'s under the deadline they were timed against.

The same lag is why `inactive` after the restore is not yet "resolved": an
alert that had not reported when the deadline ran out reads `inactive` exactly
as a resolved one does. When the runner never saw the alert firing, it believes
`settled` only once `REPORT_LAG_SECONDS` have passed since the restore, so a
late alert is waited out and the next scenario does not start on it.

## Alert state

Prometheus's port is not published, so alerts are read through Grafana's
datasource proxy, `/api/datasources/proxy/uid/prometheus/api/v1/alerts`, the
route `compose.yml`'s smoke already uses. A rule Prometheus has not loaded is
also quiet, so the runner asks `/api/v1/rules` first and refuses to start
against an alert that is already firing.

## Findings the runs made

Each is a defect in a runbook or a rule, not in this tool, and each has its
own issue; a script keeps reporting one it can reach until it is repaired, and
names in its header one it has to work around.

- **A container's stdout is empty.** The hosts log through OpenTelemetry alone
  (§13.4), so a `kubectl logs` read finds nothing on any deployment. The
  runbooks that opened with one (`outbox-broker.md`, `projection-lag.md`,
  `outbox-growth.md`, `queue-backlog.md`) now name the Loki query, which the
  scripts run through Grafana's proxy.
- **`sqlcmd` needs `-I`.** The runbooks' SQL is written for a client with
  `QUOTED_IDENTIFIER` on; `sqlcmd` leaves it off, and the outbox's filtered
  indexes refuse a write without it. The harness passes `-I`.

- **A runbook's "with the refusal as its exception" is not in the line.**
  `address-refused.md` and `contact-refused.md` tell their four causes apart by
  the exception on the `PassFailed` and `ContactRefused` lines. Loki holds the
  line without it: the exception is the entry's `exception_message` metadata,
  so a reader who greps the line for the wording finds nothing. The scripts
  filter on that field (`Logs.search(..., exception=)`) and say so in their
  headers.
- **`increase` does not scale a histogram's buckets alike.** It stops its
  extrapolation at zero, so a bucket that began the window at none reads less
  than one above it that had counted before. `PaymentPendingOverdue` takes the
  highest bucket filled, and stayed true on one check of a payment ten minutes
  old after every overdue check had left the window. The rule now reads
  `delta`, which scales them by one factor.
- **`DeliveryLagHigh` cannot see a consumer's first export.** The runbook's
  lookalike paragraph says why a crash loop raises no lag; `queue_backlog.py`
  pauses the consumer for that reason and not with the row's `stop`.

## The scripts

The runtime is the wall clock of one run on the Compose stack, from the quiet
start to the restore settling, which the runner prints on its last line
(`game day: OK in 23m16s`); a row marked not timed was run before it did and
was not timed whole, and the deadline paragraph above has when the first
three, and the erasure-overdue run, fired.

| Runbook | Alert | Cause | Runtime |
|---|---|---|---|
| `outbox-broker` | `OutboxBrokerLaneStalled` | `stop rabbitmq` | not timed |
| `projection-lag` | `OutboxLocalLaneStalled` | a table renamed through SQL | not timed |
| `outbox-abandoned` | `OutboxAbandonedRows` | a row planted at the ceiling | not timed |
| `queue-backlog` (lag half) | `DeliveryLagHigh` | `web-bff` paused for 20 seconds in each round, for 7 minutes, to outlast the `for:` | 23m16s, measured with a `for:` five minutes longer |
| `error-queue` | `ErrorQueueDepth` | a `CancelOrder` with a reason no mapper knows, sent to `ordering-commands`, which faults to `_error` | 5m11s |
| `skipped-queue` | `SkippedQueueDepth` | a message type nothing binds, sent to `ordering-stock-events` | 5m13s |
| `queue-backlog` (backlog half) | `QueueBacklogGrowing` | `web-bff` stopped, 1100 messages sent to `bff-order-events` and more topped up | 37m58s with the lag half |
| `queue-backlog` (lost consumer) | `QueueWithoutConsumer` | `stop shipping-worker`, which leaves `shipping-events` unread | not run yet |
| `address-refused` | `AddressReadRefused` | `orders:delivery-address` taken from `shipping-worker`'s service account, the worker restarted | 34m45s |
| `contact-refused` | `ContactReadRefused` | `view-users` taken from `notifications-worker`'s, the stored contacts dropped | 32m40s |
| `unscanned-shipment` | `UnscannedShipments` | a four-day-old Booked shipment planted through SQL | 4m08s |
| `unattributed-order` | `UnattributedOrders` | an unowned payment fact planted through SQL, held 900 seconds | 18m40s |
| `erasure-overdue` | `ErasureRequestsOverdue` | an Open request due a day ago planted through SQL | not timed |
| `payment-pending` | `PaymentPendingOverdue` | a three-hour-old Pending intent planted through SQL, under a reference the simulator reads as pending | 34m57s |
| `payment-review` | `PaymentNeedsAPerson` | a Pending intent of 1.00 EUR planted through SQL, which the simulator reads as 42.10 authorised | 32m46s |
| `payment-reconciliation-faults` | `PaymentReconciliationFaulting` | a Pending intent planted through SQL on a channel no host configures, held past the 25-minute `for:` | 37m23s |
| `payment-notifications-refused` | `PaymentNotificationsRefused` | eleven unsigned deliveries to the `default` channel's ingress | 32m21s |
| `payment-refund-overdue` | `PaymentRefundOverdue` | a refund accepted six days ago planted through SQL with its captured payment, under a reference the simulator reads with no refund | 5m17s |
| `payment-collection-overdue` | `PaymentCollectionOverdue` | a payment due on delivery, opened fifteen days ago, planted through SQL with no report | not run yet |
| `payment-capture-failed` | `PaymentNotCaptured` | an Authorised intent planted through SQL, under a reference whose capture the simulator declines, and a `CapturePayment` for it sent to `payments-commands` | 32m20s |
| `price-copy-late` | `PriceCopyLate` | two `PriceChanged` messages for planted prices, sent to `ordering-catalog-events` while `ordering-api` is paused for 150 seconds | not run yet |
| `receipt-overdue` | `ReceiptOverdue` | a refund's receipt due thirteen hours ago, behind a sale's that was given up, planted through SQL | not run yet |
| `receipt-failed` | `ReceiptFailed` | a sale's receipt planted through SQL for a product the simulator refuses, which the worker asks for | not run yet |
| `stuck-saga` | `StuckProcess` | a saga instance two hours in `AwaitingStock` planted through SQL, with no timer behind it | not run yet |
| `error-rate` | `ErrorRateGateway`, then `ErrorRateService` | `stop ordering-api` behind the gateway; then `stop sql` under the services | 27m36s |
| `latency` | `Latency` | `pause sql` under the loop, held past the 5-minute `for:` | 24m18s, measured with a `for:` five minutes longer |
| `outbox-growth` | `OutboxGrowth` | `stop rabbitmq`, 1100 Broker rows planted through SQL and 20 more every 30 seconds | 14m34s |

The three runs above were measured on 2026-10-10, each alone on a stack that had
just come up, and the first two before their rules took the window, the floor
and the `for:` they have now, so their seconds and deadlines are the old rules'.
`error-rate` is two runs in one, and its two phases fired after
445 and 412 seconds of a 480-second deadline. `latency` fired after 787 of 840,
with nine services over a second, which is the runbook's *everything slow
together* shape, where the script's first step now goes on to that section's
three reads as `docker stats`, the engine's CPU and memory, and the container's
limits (that run predates them), and a cold cache is not caused, because the
scenario's probes request nothing that reads `HybridCache`. `outbox-growth`
fired after 738 of 780 and asserted `OutboxBrokerLaneStalled` beside it: with
the broker stopped the age gauge is high too, so the runbook's own first check
sends its reader to `outbox-broker.md`, which is the right answer for this cause
and says growth alone cannot be told from a stall by the count. `stop sql` makes
`ErrorRateGateway` fire as well, because the gateway passes a service's 500
through, and the runbook's advice to work the backend first is that case.

The two Keycloak causes restart the worker because it keeps the token it
fetched until that expires. Their restore gives the grant back, reads the
account back, restarts the worker, and then waits out the rule's 30-minute
window, which is why they take over half an hour.

**The Payments rows, but for `payment-collection-overdue`, were measured on
2026-12-07**, on one stack and not each alone: their rows and alerts do not
meet, so five started together and `payment-review` followed once
`PaymentPendingOverdue` had fired, because both record the age histogram. Every
alert fired inside its deadline, and none was moved:

| Alert | Fired after, seconds | Deadline |
|---|---|---|
| `PaymentNotCaptured` | 132 | 210 |
| `PaymentRefundOverdue` | 136 | 180 |
| `PaymentNotificationsRefused` | 140 | 180 |
| `PaymentNeedsAPerson` | 160 | 210 |
| `PaymentPendingOverdue` | 261, then 234 | 270 |
| `PaymentReconciliationFaulting` | 1758 | 1770 |

The 261 and the 1758 are the deadline paragraph's bad phase: the sample that
held the second check arrived a second after an evaluation, so each alert waited
out a whole export, evaluation and report. `payment-pending`'s runtime is its
second run's, on a restarted worker, after the rule stopped reading an ordinary
check as an overdue one (*Findings the runs made*). The metric and label names
the six rules read were read from that stack's Prometheus, and the age
histogram's `le` values are the bounds `ReconciliationMetrics` declares,
`Overdue` among them, in seconds.

`test_payments.py` holds each plant, query and log pattern to the table, the
simulator's mappings, the runbook and the host's own wording. Each plant is an
intent with no order behind it, and for `payment-refund-overdue` a refund of it,
which the reconciliation loop claims as it would any other; the reference
decides what the simulator answers, and none of those is settled, so nothing is
published for an order no saga tracks. Two are exceptions, whose intents owe no
check, so the loop never claims them. Nothing at all acts on
`payment-collection-overdue`'s, which is the condition. A `CapturePayment`
message acts on `payment-capture-failed`'s: the refusal is published, Ordering
raises a `capture_failed` review off it, and the restore deletes that row with
the intent. The faults script is the long one. Its row faults at 0, 1, 3, 7, 15
and 30 minutes, and its window empties 20 minutes after the last fault. The
deadline runs out before the fault at 30, so the restore comes first whether or
not the alert fired, and the run ends near its 37 minutes and inside the job's
limit (*Running it in CI*). `payment-notifications-missing.md` has no script:
the simulator keeps no state, so no read of a payment it left pending ever
answers a verdict.

## The order

`walk-an-order.sh` is the route: a password-grant token for `demo` from
Keycloak, then `POST /api/v1/orders` through the gateway. `harness.Orders` is
that route in Python, and the suite reads the script and fails if its
addresses, client or product stop agreeing.

## The coverage test

Every file in `docs/runbooks/` except `check.py`'s `NOT_A_RUNBOOK` has a
script or a stated reason not to. The test reads the directory and keeps no
list of runbooks, so a new runbook fails it until it is dealt with.

- `NOT_ON_COMPOSE` is permanent and carries its reason, and it is the only
  reason there is: every other runbook has a script.
- A script causes every rule the Compose Prometheus loads that names its
  runbook. The test reads the rules through `check.py`'s own parser, so a
  rule added to a scripted runbook, or a further rule on one (`check.py`'s
  `SHARED_RUNBOOKS`), fails it until the script has a phase for it as `NEXT`.

## Running it in CI

`.github/workflows/game-day.yml` runs the suite on the pull requests that touch
what it reads. The game day itself is `workflow_dispatch` only, and is not
scheduled.

A dispatch plans its runbooks with `game_day.py --matrix` and gives each its
own job and its own stack, so a scenario that dies cannot poison the next and
the longest runbook bounds the dispatch, not the sum. The job's
`timeout-minutes`, in the workflow, has to outlast the longest a script may
wait, not the longest run timed in *The scripts*: its deadlines and settles
and what its own cause and steps block for, every phase where a runbook has
several, and the stack's build and start, which a runtime does not include.
`test_coverage.py`'s `JobLimit` holds the limit to the scripts, so a longer
window fails there rather than in a dispatch.
A job that times out still runs its teardown.

Why it is not scheduled: the timed runbooks alone are over six hours of runner
time, and the suite already runs on every pull request that changes what a
script reads, which is where an alert rule and its script drift apart. A
schedule would add a nightly cost to catch a stack that changed under an
unchanged rule, and nothing has yet shown that happen. It is a new decision,
owed an issue, once a runbook goes stale between dispatches.
