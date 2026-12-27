# ADR-409 — A failed gRPC call is a failure to the alerts and the canary, and an event stream is no latency (#3081, #3082, #3087), amending ADR-047

**Decision.** The error-rate alerts and the canary's `http` signal count a gRPC
answer as failed where its status is one of those
[§13.6](../13-observability.md) names as the server's, beside every 5xx. The
latency alert and the canary's p99 leave out a response that is an event stream.

`RequestMetricTags` puts both facts on `http.server.request.duration`, as
`rpc.grpc.status_code` and `http.response.streamed`. It reads them from the
response, for every host, and tags only a gRPC answer or a stream.

The canary counts a series born inside its window at its value, in the numerator
and the denominator of every signal
[ADR-047](ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md)
gives it. The alerts keep `rate`.

**Why.** gRPC answers HTTP 200 and carries its error in `grpc-status`. A release
that failed every gRPC call was promoted, and no alert named it. A stream
held open for its reader reads as the slowest request there is, so a service
with a few of them looked slow whatever its other requests did.

A list of stream routes in both queries was rejected. The gateway relays a
stream under a catch-all route that carries other requests as well, and a list
has to be told of each new stream. Switching the metric off for a stream was
rejected too: its failures would go uncounted, and the gateway would still time
it.

The statuses are the ones OpenTelemetry's conventions call a server's error. The
rest say the caller asked for something it may not have, and counting them would
page for what a 4xx does not.

`rate` and `increase` measure from a series' first sample. A new pod's first
export may already hold its failures, and a canary is all new pods, so the
errors it made on starting were the ones missed. An alert reads a service that
has been running, and a fault that goes on raises the series it is counted on.

**Consequences.** While a release that has these tags is judged against a stable
track that does not, the stable track's gRPC failures are not counted and its
streams are still timed. For that one rollout the error comparison is stricter
than it should be, and the latency comparison is looser for a host that serves
or relays a stream. The absolute thresholds hold throughout.

A series with no sample at the window's start that then came back counts at its
full value, on either track. That needs a pod whose telemetry stopped and
resumed.

A call its caller gave up on is `CANCELLED` and no failure, though the handler
throws and gRPC answers `UNKNOWN`. A caller that timed out looks the same from
the service, so such a call shows in the service's latency and in the caller's
own errors, not in the service's.

A business refusal a service answered with one of the named statuses would count
as its failure, so a refusal takes one of the others.

**Amends**
[ADR-047](ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md).

**Amended by
[ADR-412](ADR-412-an-alert-asks-for-a-second-failure-and-counts-a-new-series-at-its-value-and-its-cases-run-in-ci-3083.md)**:
the error-rate alerts count a series born inside their window at its value too,
and the latency alert keeps `rate`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
