# Runbook — latency

| | |
|---|---|
| Alert | `Latency`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | p99 > 1 s over 10 minutes, per service, by at least two requests that slow, event streams and health probes left out ([§13.6](../backend-architecture/13-observability.md)) |
| Signal | `http.server.request.duration`, ASP.NET Core instrumentation ([§13.2](../backend-architecture/13-observability.md)) |
| Owner | The service team ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

The slowest one per cent of requests are taking over a second. Users are
waiting. The [§13.7](../backend-architecture/13-observability.md) targets this
sits above are p95 < 100 ms for commands and < 80 ms for queries, so a p99 at
one second is an order of magnitude out, not a near miss.

**An event stream is not in this number.** It is held open on purpose, so its
duration says how long somebody watched. A query of your own that leaves out
`http_response_streamed!="true"` shows the stream's route as the slowest there
is, on the gateway and on `Web.Bff` alike, and it is not the cause.

## Separate the endpoint from the service

A service-wide p99 is almost always one route.

```promql
histogram_quantile(
  0.99,
  sum by (service_name, http_route, le) (
    rate(http_server_request_duration_seconds_bucket{http_response_streamed!="true", http_route!~"/health/live|/health/ready|/health/startup"}[10m])
  )
)
```

Two shapes, and they lead opposite ways:

- **One route slow, the rest flat** — a query plan, a projection, or a peer.
  Continue below.
- **Everything slow together** — saturation or a shared dependency. Skip to
  *Everything is slow* at the bottom.

## Read the trace waterfall, not the logs

`request.duration` is recorded by `LoggingBehavior` from dispatcher entry to
result ([§13.3](../backend-architecture/13-observability.md)), so a gap between
it and `http.server.request.duration` is time spent **outside** the pipeline —
model binding, authentication, middleware. That comparison is the fastest way to
tell "the handler is slow" from "the request is slow".

Inside the handler, the waterfall names the span. The usual suspects, in the
order they turn up here:

### A lost index

The regression this alert exists for: a query that was 40 ms is now 4 s and no
unit test noticed. §6.5's read side is Dapper on raw SQL, so the statement is in
the handler and can be run directly.

```sql
SET STATISTICS IO, TIME ON;
-- paste the handler's statement with representative parameters
```

A scan where there was a seek is the answer. Check the migration history for an
index that was dropped or renamed, and check the *shape of the parameters* —
[§6.5](../backend-architecture/06-cqrs.md)'s cursor pagination degrades badly if
a caller pages deep with a sort the index does not cover.

### A cold or missing cache

If the path reads through HybridCache, a hit-ratio collapse presents as latency
before it presents as anything else. See [`redis-cold.md`](redis-cold.md).

**This branch has one reader.** Catalog's `GET /v1/catalog/products/{id}`
reads through `HybridCache` (E.3.3), so an emptied or paused `redis-cache`
shows first as that route's p99 and nowhere else; no other query reads one.

### A slow peer

There are two synchronous hops between services on a request path, each its
request's one —
BFF → Catalog for pricing, and BFF → Notifications.Api for a device
registration or a notification preference
([§9.7](../backend-architecture/09-messaging.md), ADR-017, ADR-117, ADR-120) —
and they are the only peers that can make an HTTP request wait. A deployment
whose `Ordering:Pricing:Mode` is `External` adds a third party: a quote, an
order and a cart wait on its pricing service
([ADR-347](../backend-architecture/adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md),
[ADR-349](../backend-architecture/adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)),
and `ordering.pricing.duration` says how long, by outcome. One whose BFF has
`Assistant:PhotoScan` on adds two more: opening a scan waits on Ordering, and a
frame waits on the model provider, for `FrameReader.ReadTimeout` at most, so a
frame of several seconds is no fault
([ADR-369](../backend-architecture/adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)).
If the BFF is
the service alerting, check which route is slow, then the callee's
own p99, then the resilience handler's timeout hierarchy —
`ServiceOptions.OperationTimeout` is 20 s and a request sitting near it is a
peer that has stopped answering rather than one that is merely slow.
Shipping's worker calls Ordering for an address (ADR-052), and a slow answer
there shows up as a shipment that has not booked rather than as latency:
nothing is waiting on it, and the row backs off. Notifications'
worker reads a mailbox from Keycloak on the same terms, and a slow answer
there is a notification waiting at `contact` on `notifications.waiting`,
which [`queue-backlog.md`](queue-backlog.md) reads.

Everything else crosses the broker and cannot make an HTTP request wait. If a
trace shows a command handler blocking on a message, that is a design defect and
a bug report, not an incident action.

### A projection the write path waits on

It should not. §6.3's `TransactionBehavior` commits the aggregate and the outbox
row in one transaction and the dispatcher delivers afterwards, so a slow
projection shows up as [`projection-lag.md`](projection-lag.md), not here. A
trace that contradicts that is worth escalating on its own terms.

## Everything is slow

Check, in this order:

```bash
kubectl -n <ns> top pods
kubectl -n <ns> top nodes
kubectl -n <ns> get pod <pod> -o jsonpath='{.spec.containers[*].resources}'
```

- **CPU starvation, and *not* CFS throttling.** §15.3's charts set a memory
  limit and deliberately **no CPU limit** — and throttling is a property of a
  *limit*, so with none set the kernel cannot throttle this container at all.
  A request affects scheduling and the proportional share under contention,
  which is starvation rather than throttling and looks different: the pod gets
  less CPU than it wants while `container_cpu_cfs_throttled_seconds_total`
  stays flat.

  An earlier version of this file said to `kubectl describe pod | grep throttl`,
  which reports nothing of the kind — `describe` has no runtime throttling
  field — so it would have read as "not throttled" whatever was happening.
  Check the node's own saturation and the pod's actual resources instead, and
  confirm from the metric if one is exported:

  ```promql
  rate(container_cpu_cfs_throttled_seconds_total{pod=~"<pod>.*"}[5m])
  ```

  A non-zero reading there means a CPU limit exists that these charts did not
  set, which is its own finding.
- **Connection pool exhaustion.** A dependency that got slower turns into a pool
  that is empty, which makes every unrelated query slow. The tell is that
  latency rose everywhere at once, a few seconds after one thing got slower.
- **A neighbour on the node.** Check whether the alert is per-pod or
  per-service.

## Mitigation

Scaling out helps saturation and does nothing for a lost index — check which
before reaching for replicas. If the cause is a deploy, roll back; §15.5's
canary watches p99 for exactly this reason and should have held it.

## Closing it

The alert clears once the slow requests have left its ten-minute window. Confirm
the p99 came down **at the route that caused it**, not on the service average —
a quiet hour flatters a service-wide quantile while the bad route is still bad.
