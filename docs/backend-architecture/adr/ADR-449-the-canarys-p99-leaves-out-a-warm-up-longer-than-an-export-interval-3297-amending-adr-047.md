# ADR-449 — The canary's p99 leaves out a warm-up longer than an export interval (#3295, #3297), amending ADR-047

**Decision.** The canary reads its p99 over the dwell less a warm-up at its start, on both tracks and for every signal
[ADR-047](ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md) gives it. The error rate and the count
of requests still cover the whole dwell. The warm-up is `WARM_UP_MINUTES` in `deploy/canary/analysis.py`, and it is
longer than the SDK's metric export interval and a scrape's delay together. `canary.py check` refuses a rung but the
last whose dwell is not longer than it. The cluster run exports at the SDK's own interval, so it reads what a deployed
pod would send.
**Why.** A new pod's first messages are its slowest, and the stable track it is compared with is warm. On the cluster
run a good release was rolled back at the 50% rung on those messages alone, at 0.47 s against 0.23 s.

The cut is by when a sample was exported. A series with no sample at the cut counts whole, so a pod whose first export
comes after it has its first messages in the p99. The first warm-up was one minute, which is the SDK's default interval,
and the cluster run did not show the fault because it exported every five seconds.

A cluster run on 2026-12-31 at the default interval, with two minutes of warm-up and dwells of five, had the first
export of every canary pod in Prometheus 50 to 56 seconds after its dwell began. One minute would have cut them off with
4 to 10 seconds to spare, on a path that pushes and has no scrape in it. A deployment whose Prometheus scrapes the
collector adds up to a scrape interval, and 15 seconds of it puts them after the cut. At the 25% rung the canary's p99
was 0.073 s over the whole dwell and 0.024 s after the warm-up, where the stable track read 0.025 s and 0.024 s. The
good release was promoted, and the one that errors and the one that is slow were refused.

Setting a shorter export interval in every service was rejected: it multiplies the samples every service sends, all day,
for the sake of a rollout.
**Consequences.** A release that is slow only while it starts is promoted. Its failures while it starts still count.

A dwell needs more than one export after the warm-up, since `increase` reads nothing from a single sample. `check` does
not hold that: a dwell only a minute longer than the warm-up passes it, and its rung may then find no p99 and roll back.
The plan's dwells are well above it.

A service that sets a longer export interval, or a Prometheus that scrapes less often than the warm-up leaves room for,
brings the fault back, and so does a pod the autoscaler starts after the cut. On the canary a good release may be rolled
back. On the stable track the p99 the canary is compared with rises, so a slow release may pass that comparison.

The run did not show a first export after a one-minute cut, only how near to it they came. At its 50% rung both tracks
read slow late in the window, 0.829 s against 0.516 s, and the warm-up does nothing about such a stall.

**Amends**
[ADR-047](ADR-047-the-canary-judges-each-workload-on-the-signals-it-receives.md).

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
