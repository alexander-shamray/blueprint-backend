# ADR-412 — An alert asks for a second failure and counts a new series at its value, and its cases run in CI (#3083, #3084, #3089), amending ADR-409

**Decision.** The error-rate, latency and delivery-lag alerts of
[§13.6](../13-observability.md) ask for a second failed request, slow request
or late message beside their ratio or percentile, and the first two leave health
probes out. The error-rate alerts count a series born inside their window at its
value, as the canary does; the latency and delivery-lag alerts keep `rate`.

A ticket names a working queue nobody reads. It leaves out an endpoint an
operator switched off, which the host reports in
`messaging.endpoint.switched_off`, and a release an operator suspended.

A finished migration Job stays until the next one of its name or its time to
live, and `MigrationJobFailed` judges the newest Job of each workload: failed,
or unfinished past the age a release is stuck at.

The alert cases run in CI, with the `promtool` inside the image the Compose
stack ([§14.1](../14-local-development.md)) pins for its Prometheus.
**Why.** At low traffic one failure is more than any percentage, so one request
paged, while failures minutes apart left the window before the next arrived. A
pod whose first export already holds its failures showed `rate` nothing, and a
service that has just started is where failures are likeliest.

A queue with no reader crossed no threshold until its backlog did, and the lag
metric is recorded by the consumer that was missing. The broker cannot say why
a queue has no reader, so the host that decided it does.

A Job kept only on failure went on paging after a later release succeeded, and
nothing in the cluster showed that it had. A count of active pods misses a Job
whose pod was refused, because it has none.

Three alternatives were rejected. Comparing a queue's readers with those of an
hour before forgets the loss after that hour. A time to live alone would have
stopped the old page only when it ran out. An image of Prometheus pinned for
the cases alone is a second version to keep in step with the one that runs.
**Consequences.** One failed request pages nobody, however bad it is, and a
service that serves very little may need several minutes and a second failure
before anybody hears of it. The first is in the logs and the traces alone.

The queue ticket reads the host's word for its switches. When a host goes down,
its word goes with it, and a queue it had switched off is ticketed until it is
back.

Each workload keeps its last finished migration Jobs in the namespace for as
long as their time to live, where only a failed one used to stay.

**Amends**
[ADR-409](ADR-409-a-failed-grpc-call-is-a-failure-to-the-alerts-and-the-canary-and-an-event-stream-is-no-latency-3081.md),
whose alerts all kept `rate`. The queue ticket reads the switches of
[ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md).

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
