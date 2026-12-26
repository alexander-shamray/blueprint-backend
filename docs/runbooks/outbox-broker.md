# Runbook — broker lane stalled

| | |
|---|---|
| Alert | `OutboxBrokerLaneStalled`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | `outbox.oldest.age{lane="Broker"}` > 2 minutes |
| Signal | `OutboxMetrics`, in the namespace `Common.Infrastructure.Outbox` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | Platform — a broker-lane stall is usually a shared-broker fault ([§13.8](../backend-architecture/13-observability.md)) |

## Whose service

The alert fires for any service that exports the gauge, and its `service_name`
label says which. **The examples on this page and on
[`outbox-abandoned.md`](outbox-abandoned.md),
[`projection-lag.md`](projection-lag.md) and
[`outbox-growth.md`](outbox-growth.md) are Ordering's**, the worked case, and
read for another service by taking the prefix of its `service_name` (`Ordering`
in `Ordering.Api`):

| In the example | For the alert's service |
|---|---|
| `{service_name="Ordering.Api"}` | the alert's `service_name` |
| `ordering.OutboxMessages` | the prefix, lower-cased, as the schema: `catalog.OutboxMessages` |
| `AddOrderingInfrastructure` | `Add<Prefix>Infrastructure`: `AddCatalogInfrastructure` |
| `-l app.kubernetes.io/name=ordering-api` | the service's workload name, as its chart's `workload.name` has it: `catalog-api` |

Silence from a query that names the wrong `service_name` means nothing: it
reads the wrong service's log and says nothing about the stalled one.

## What it means

This service has integration events written to its outbox that it has not
managed to publish. **Other services are working from stale data**, and any saga
waiting on one of these events has stopped advancing.

The threshold is two minutes rather than the local lane's thirty seconds because
the broker lane crosses a network: it is meant to absorb a short RabbitMQ blip
or a rolling broker restart without paging anyone. Two minutes means it did not.

## What is *not* affected

Nothing user-facing, yet. §6.3 commits the aggregate and its outbox row in one
transaction, so writes are still succeeding and the data is safe — this is a
delivery failure, not a data-loss one. That changes if rows reach the attempt
cap, which is [`outbox-abandoned.md`](outbox-abandoned.md).

## Is the dispatcher running, or is the broker refusing?

These fail identically on the graph and need opposite responses. Read the
service's log in Grafana's Explore, on the Loki data source, over the last
thirty minutes, longer than the backoff ladder's longest step
(`OutboxDispatcher.BackoffBaseSeconds`, doubling up to
`OutboxDispatcher.BackoffAttemptCap`): the dispatcher logs nothing on a
success, so a running dispatcher whose rows are deep in that ladder can be
silent for a shorter window. The hosts log through
OpenTelemetry alone
([§13.4](../backend-architecture/13-observability.md)), so `kubectl logs` shows
nothing, and that silence is not the dispatcher's.

```logql
{service_name="<the alert's service_name>"} |~ "Outbox claim failed|Outbox (fail|complete|hand-back) statement failed|Outbox message|Outbox publish blocked|Broker unreachable"
```

- **`Outbox claim failed`**, or an **`Outbox … statement failed`** naming
  `fail`, `complete` or `hand-back` — the dispatcher cannot reach *SQL Server*,
  to claim, or to record what became of a row. This is a database incident
  wearing an outbox costume; readiness should be red too
  ([§13.5](../backend-architecture/13-observability.md)).
- **`Outbox message … failed, attempt N of 10`** — the dispatcher is running and
  delivery is failing. Continue below.
- **`Outbox publish blocked`** — the dispatcher is running and the broker took
  no publish within `BrokerDeadline.Limit`: it is in an alarm, or down with the
  bus retrying inside the publish call. The rows went back uncharged, so this
  outage abandons none of them, and the line repeats about every
  `OutboxDispatcher.BrokerPauseSeconds` plus `BrokerDeadline.Limit`, the pause
  and then the next try, until the broker takes one. Start at
  step 4 below, or at step 5 where the rows going back are `Local` ones: without
  the plugin a scheduled send is held the same way.
- **`Broker unreachable`**, from MassTransit's `Retrying hh:mm:ss: Broker
  unreachable: <host>` — the broker is down. The bus logs it whether or not the
  dispatcher is running; a running one adds `Outbox publish blocked`, so this
  line alone for longer than a minute means the pod and the registration want
  checking, as under silence. Continue below.
- **Silence**, none of these — the dispatcher is not running at all. Check the
  pod is up and that `AddHostedService<OutboxDispatcher>()` survived the last
  change to the service's `Add<Prefix>Infrastructure`; a registration nothing
  resolves at startup fails quietly, and the service reports ready regardless.

## Check RabbitMQ, in this order

Through the Management API, with the port-forward and the curl config
[`error-queue.md`](error-queue.md) sets up, from an operator credential carrying
`monitoring`, which sees every node and connection, and `policymaker` for the
policy list below. Not `rabbitmqctl` through `kubectl exec`: that needs
`pods/exec` on the broker and authenticates with the node's Erlang cookie,
which is full control of the node with no broker account behind it.

```bash
api() {
  curl -sS --config "$HOME/.rabbit.curl" "http://localhost:15672/api/$1"
}
api 'nodes?columns=name,running,mem_alarm,disk_free_alarm'
api 'queues?columns=name,messages,consumers'
api 'connections?columns=user,state'
```

1. **Reachable?** A DNS or NetworkPolicy change is the commonest cause and the
   least obvious — the connection string is fine, the host simply is not
   routable from this pod any more.
2. **Credentials?** `ConnectionStrings__RabbitMq` is an External Secrets–managed
   Secret ([§15.4](../backend-architecture/15-cicd-deployment.md)); a rotation
   that reached the vault and not the pod presents exactly like this. Compare
   the mounted secret's version with the vault's.
3. **Queue at its length limit — and read the overflow mode before deciding
   what happened.** A queue at `max-length` does **not** block the publisher by
   default: `drop-head` discards the *oldest* messages and the publish
   succeeds, so this lane would not stall at all — it would lose messages
   silently, which is a worse incident wearing no symptoms. Only
   `reject-publish` and `reject-publish-dlx` refuse the publisher, and only
   those can produce the stall this alert fired on.

   ```bash
   api 'queues?columns=name,messages,arguments,policy'
   api 'policies'
   ```

   The limit and the mode arrive either as queue `arguments`
   (`x-max-length`, `x-overflow`) or from a `policy`, so both have to be read —
   `queues?columns=name,messages` alone shows a full queue and nothing about
   what it does when full.

   If the mode is `drop-head`, **this alert is not your problem and the missing
   messages are**: go and find out what was dropped. If it rejects, drain the
   consumer rather than raising the limit.
4. **Memory or disk alarm?** The `nodes` call reports both. An alarmed node
   blocks publishers, which looks like a hang rather than an error, and reaches
   the log as `Outbox publish blocked`. Local rows go on meanwhile.
5. **The delayed-exchange plugin.** ADR-021 schedules saga timeouts on it, which
   is why §14.1's RabbitMQ image is built rather than pulled. A broker that came
   back without the plugin accepts ordinary publishes and fails scheduled ones.

## While it is stopped

Nothing needs replaying by hand. The dispatcher polls twice a second, and every
row is retried until it is delivered or hits the attempt cap, which a blocked
publish does not count towards
([§9.4](../backend-architecture/09-messaging.md)); §9.5's inbox filter makes
redelivery safe on the consumer side, so a burst after recovery is not a hazard.

**What recovery does *not* promise is order.** The claim takes `TOP (100) …
ORDER BY OccurredAt` with `READPAST`, so each replica leases its own batch and
delivers it independently — a later batch on one replica can publish before an
earlier one on another. §9.4 treats the outbox as unordered by design and
consumers are built for it. An earlier version of this file said rows "keep
their place in `OccurredAt` order", which is a guarantee the platform does not
make and one an on-call might otherwise rely on while reconciling.

**Do not delete rows to clear the backlog.** They are the only copy of those
events.

## Recovering

Once the broker is back, watch the gauge fall rather than assuming:

```promql
max by (service_name) (outbox_oldest_age_seconds{lane="Broker"})
max by (service_name) (outbox_pending_count{lane="Broker"})
```

The age gauge should drop to near zero within a minute or two of the backlog
draining — **except for the rows the outage itself failed.** A row handed back
from a blocked publish waits only `OutboxDispatcher.BrokerPauseSeconds`, its
`Attempts` unchanged and its `LastError` naming `BrokerBlockedException`. A
failure, a publish the broker refused, pushes a row's `LockedUntil` out along
§9.4's backoff ladder (`OutboxDispatcher.BackoffBaseSeconds`, doubling up to
`OutboxDispatcher.BackoffAttemptCap`), and the claim skips a row until that
passes. So after a long outage the oldest rows sit out their backoff while newer
ones drain, and the age gauge — the oldest unprocessed row, waiting or not —
holds for up to the ladder's longest step with nothing wrong. A count that falls
while the **age does not** is therefore not yet a poison message. Read the old
rows twice, a backoff step apart: a row in backoff keeps its `Attempts` until
its `LockedUntil` passes, then is delivered and leaves. A row whose `Attempts`
rise and whose `LastError` is rewritten after the broker came back is failing on
its own — a poison message, and [`outbox-abandoned.md`](outbox-abandoned.md)
once it hits the cap. Its `LockedUntil` will be in the future too, since every
failure sets the next step, so that column never tells the two apart; only
`Attempts` and `LastError` compared across the two reads do. Read it now rather
than waiting:

```sql
SELECT TOP 10
    Id,
    MessageId,
    MessageType,
    Attempts,
    LockedUntil,
    LastError = LEFT(LastError, 500)
FROM <schema>.OutboxMessages
WHERE ProcessedAt IS NULL
    AND Lane = 'Broker'
ORDER BY OccurredAt;
```

## What downstream is missing

Worth writing into the incident record, because it is the part nobody
reconstructs afterwards. §3.2 owns the contract map; for Ordering's broker lane,
the worked case, the consumers are the services subscribed to `OrderPlaced`,
`OrderCancelled` and the rest of §9.6's published set. Each of them has been
operating on a world that stopped at the timestamp of the oldest unshipped row.
