# ADR-047 — The canary judges each workload on the signals it receives

**Decision.** [§15.5](../15-cicd-deployment.md)'s analysis judges a workload on
the **signals it declares** in `deploy/canary/canary.json`, and
`read_prometheus.py` fetches those and no others. Three signals exist. `http` is
ASP.NET Core's request histogram with the probe routes excluded by an
`http_route` matcher, and it is held to both of
[§13.6](../13-observability.md)'s absolute thresholds. `consume` is
MassTransit's consume instruments — attempts, faults and duration — and `saga`
is its saga instruments, which count a state machine's messages apart from the
consume ones; each is held to §13.6's error threshold as a fault rate, while its
duration is compared with the stable track only. Every declared signal is
compared with the stable track, and every declared signal must reach
`minimumRequests` on its own; an absent, quiet, unfetched or undeclared signal
is a rollback, as is a workload declaring none. `canary.py check` holds the
declarations to the code: a service whose tree registers a MassTransit consumer
declares `consume` and one that registers a saga declares `saga`, or carries a
non-empty `consumeExemption` or `sagaExemption` that argues why not; an
exemption on a service with nothing to exempt, or beside the signal it exempts,
fails, and a declared message signal needs its registration. Every workload is
an ASP.NET Core host, so one that does not declare `http` argues a non-empty
`httpExemption`; Inventory's, for admin routes too quiet to reach the minimum,
is the first. The queries are code: `canary.py` renders one PromQL template per
signal and role, and the plan declares signals and holds no query text. Every
MassTransit series a template reads must be an exact entry in a table of
exported series, verified against the pinned MassTransit version, and the check
fails when the pin moves. The probe exclusion is derived from every route
`MapHealthChecks` maps, found by scanning `src/`, and an `http` query is refused
where a mapped route cannot be read.

**Why.** The analysis read one HTTP histogram for every workload, filtered on
service and track alone, and that was blind in two directions. The library
chart's probes call `/health/live`, `/health/ready` and `/health/startup` often
enough to pass `minimumRequests` inside one dwell by themselves, so a canary
that served no real request was judged healthy on its own probes. And a workload
whose business work arrives on the broker was judged by none of it: Inventory's
HTTP surface is an admin route and its commands and events arrive on queues, and
Ordering's saga and command endpoints are the same for half of its work. A
release whose consumers fault on every message could climb the whole ladder, and
so could one whose saga does while its consumers are healthy, since the saga's
faults never reach the consume series. The queries are code because a hand-held
query can keep its series and change its meaning — a matcher, a coalesce, a
quantile — in more ways than a gate over its text can enumerate. A quiet signal
resolves to a rollback rather than to a pass on the other signal, because a
workload promoted on its HTTP traffic alone has not been observed doing the rest
of its job — which is the defect, restated for one dwell. Consume duration keeps
no absolute number because no alert owns one, and inventing a threshold for the
canary alone would be the one number in the plan nothing else agrees with; the
stable-track comparison needs no owner. The consumer and saga rules are scans
with an argued escape rather than lists, because a service gains a consumer or a
saga by registering one, and a list is what goes stale when it does. The series
table is exact rather than matched by prefix because a near spelling — a
`_seconds` bucket on a millisecond histogram — is a series nothing exports.

**Consequences.** A consume-judged canary needs `minimumRequests` messages on
its own share of the queue within a dwell, so on a quiet day it rolls back a
healthy release; that is the price of refusing to promote on no evidence, and it
lands hardest on Inventory, whose work is almost all broker traffic. The share
itself is not the replica ratio
[ADR-022](ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)
computes: the two tracks are competing consumers on one queue, so the canary's
portion follows prefetch and processing speed, and one that fails fast can take
more than its pods' share. The fault rate counts attempts, so a message that
fails twice and then succeeds under the retry policy still counts two faults —
the stricter reading, kept deliberately. The message series' Prometheus spelling
— the unit suffixes the OTLP mapping appends to MassTransit's `ea` and `ms` — is
not verified against a running backend, on the same terms as ADR-022's
`deployment_track` requirement: a wrong spelling matches nothing and rolls every
consume- or saga-judged rung back rather than promoting. A MassTransit upgrade
is a red gate until somebody re-reads the package and moves the verified
version, which is a chore the pin now carries. The verified version is not a
second owner of the pin, which [change-locality](../../change-locality.md) §2
keeps in `Directory.Packages.props`: it records what the table was read against,
and it exists to disagree with the pin until someone reads the new package.
Deriving it from the pin would make the check agree with any upgrade it has
never seen. Catalog carries the first exemption: its one consumer is a
projection fed at a rate another service's traffic sets, faults there already
reach a paging error queue, and the reads it serves are judged by `http`.

**Superseded in part by [ADR-142](ADR-142-the-canarys-masstransit-check-holds-the-series-table-to-a-list-of-verified-versions-supersedes-the-single-version-rule-of-adr-047.md)**,
which replaces the single verified version with a list: the check fails when the
pin is none of the verified versions, and an upgrade to a listed version passes.

**Amended by
[ADR-409](ADR-409-a-failed-grpc-call-is-a-failure-to-the-alerts-and-the-canary-and-an-event-stream-is-no-latency-3081.md)**:
the `http` signal counts a gRPC failure beside a 5xx and leaves event streams
out of its p99, and every signal counts a series born inside its window at its
value.

**Amended by
[ADR-449](ADR-449-the-canarys-p99-leaves-out-a-warm-up-longer-than-an-export-interval-3297-amending-adr-047.md)**:
every signal's p99 leaves out a warm-up at the start of its window.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
