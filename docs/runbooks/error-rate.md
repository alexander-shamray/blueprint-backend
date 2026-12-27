# Runbook — error rate

| | |
|---|---|
| Alerts | `ErrorRateGateway` and `ErrorRateService`, in `deploy/observability/alerts/platform-alerts.yaml` — one condition, split by §13.8's ownership |
| Condition | Failed requests > 1% of all over 15 minutes, per service, the health probes left out: a 5xx, or a gRPC status that is the server's fault. One failure alone never fires it, however few the requests ([§13.6](../backend-architecture/13-observability.md)) |
| Signal | `http.server.request.duration`, ASP.NET Core instrumentation ([§13.2](../backend-architecture/13-observability.md)) |
| Owner | Platform for the gateway, the service team for a service ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

One request in a hundred is failing. Users are seeing errors **now**, which is
what makes this a page rather than a ticket.

**A gRPC failure is an HTTP 200**, its error in `grpc-status`, so a service that
answers gRPC can fire this with no 5xx anywhere: read `rpc_grpc_status_code`
beside `http_response_status_code`.

**A 4xx is not this alert and must not be added to it.** [§10.5](../backend-architecture/10-api-gateway.md)
maps `Error.Rule` to 422 and `ValidationException` to 400, both of which are the
system correctly refusing a request. Widening the condition to `4..|5..` is the
fastest way to make this pager ignorable.

## First, decide whether it is the edge or a service

The alert is grouped by `service_name`, so the label already says. The
distinction matters because the gateway has no domain and no database
([§10.1](../backend-architecture/10-api-gateway.md)) — a 5xx there is routing,
auth, or a backend that is not answering, never business logic.

```promql
sum by (service_name, http_route) (
  rate(http_server_request_duration_seconds_count{http_route!~"/health/live|/health/ready|/health/startup", http_response_status_code=~"5.."}[15m])
  or rate(http_server_request_duration_seconds_count{http_route!~"/health/live|/health/ready|/health/startup", rpc_grpc_status_code=~"2|4|12|13|14|15"}[15m])
)
```

**A new pod's first failures read 0 here.** `rate` needs a series to grow, and a
pod that failed before its first export starts with those failures already
counted. The alert counts them, so where this shows nothing for the service it
names, drop the `rate` and the window and read the counts themselves.

If `service_name` is the gateway **and** a backend is also alerting, work the
backend first: the edge is reporting its downstream, and fixing the downstream
clears both.

## Then correlate to a deploy

Most 5xx spikes start at a rollout.

```bash
kubectl -n <ns> rollout history deploy/<workload>
kubectl -n <ns> get events --sort-by=.lastTimestamp | tail -30
```

A spike that begins within a minute or two of a rollout is that rollout until
proven otherwise. `kubectl rollout undo deploy/<workload>` is the shortest path
back, and the canary policy of [§15.5](../backend-architecture/15-cicd-deployment.md)
should already have caught it — if it did not, that is a second finding to
raise after the incident.

## Read one failing request end to end

A correlation ID is on the response and the request's log lines, and one the
caller sent is on no span ([§10.4](../backend-architecture/10-api-gateway.md)),
so use it to find the trace ID, which reconstructs the path.

1. Take the trace ID from a failing response's `traceId`, where it is the second
   field, or from any log line that carries its `X-Correlation-Id`.
2. Query traces for it, and read the waterfall for the first span that faults.
3. Query logs for the same trace ID across **all** services, not just the one
   that alerted — the exception is often thrown one hop in.

**The exception message is in the log, never in the response.** §10.5's
ProblemDetails deliberately carries no stack trace and no internal detail, so
reading the response body will not tell you what broke.

## The usual causes, in the order they occur

- **A dependency is down.** Check readiness for the service and its neighbours:
  a database that has gone away shows up as `/health/ready` failing
  ([§13.5](../backend-architecture/13-observability.md)) and the pod leaving the
  Service's endpoints. If readiness is green and 5xx is high, the dependency the
  failing path uses is *not* one readiness covers — say so in the postmortem,
  because that is a gap worth closing.
- **A migration ran and the code did not.** See
  [`migration-failure.md`](migration-failure.md); the reverse case — code ahead
  of schema — surfaces here as `SqlException` naming a missing column.
- **An unhandled exception on a new path.** The trace names the method. This is
  the case where a fix ships rather than a rollback, but roll back first and fix
  second.
- **Saturation.** Check CPU throttling and the connection pool before
  concluding it is a bug: a pool exhausted by a slow dependency raises
  timeouts, and timeouts surface as 5xx.

## Mitigation before diagnosis

In order of preference: roll back the deploy; scale out if the trace shows
saturation rather than a defect; shed load at the edge by tightening the
relevant §10.3 rate-limit policy. Only the first of those is a fix — the other
two buy time and must be reverted in the same incident.

## Closing it

The alert clears on its own once the failures of the last fifteen minutes are 1%
of the requests or fewer, so up to fifteen minutes after the last of them.
Before closing, check that the errors stopped rather than the *traffic* stopped:
a service nobody can reach has an excellent error rate.

```promql
sum by (service_name) (rate(http_server_request_duration_seconds_count{http_route!~"/health/live|/health/ready|/health/startup"}[15m]))
```

If that has collapsed too, this is [`business-volume.md`](business-volume.md)
and the incident is not over.
