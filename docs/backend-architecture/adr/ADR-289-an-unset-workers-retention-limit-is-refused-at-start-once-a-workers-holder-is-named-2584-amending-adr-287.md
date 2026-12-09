# ADR-289 — An unset worker's retention limit is refused at start once a worker's holder is named (#2584), amending ADR-287

**Decision.** **The Privacy host refuses to start when
`Privacy:WorkerResponders` names a holder and `Privacy:WorkerRetentionLimit`
is not set.** `PrivacyOptions.WorkerRetentionLimit` is unset rather than zero
when no value is given, `PrivacyOptionsValidator` refuses it so, and zero stays
the explicit none
[ADR-276](ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)
gives it. With no worker's holder named the limit may stay unset, since no
request about a worker is raised.
**Why.**
[ADR-287](ADR-287-a-workers-holders-and-retention-limit-are-privacy-chart-values-held-empty-by-adr-126-2512.md)
had only the chart's render require the limit, and its consequences named the
gap: a deployment that sets the keys outside the chart, Compose or an
operator's own ConfigMap, got a zero limit nobody chose, and a holder that
truthfully keeps an employment record stayed missing on every request about a
worker. The limit is the adopter's reading of the law
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)),
and a missing statutory value fails at start there.
**Consequences.** This replaces ADR-287's consequence that only the render
requires the limit; the render's own check stays, so a chart install still
fails before a pod starts. A deployment outside the chart that names a worker's
holder and no limit, which started before, now does not, and has to write
`00:00:00` to say it keeps nothing.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
