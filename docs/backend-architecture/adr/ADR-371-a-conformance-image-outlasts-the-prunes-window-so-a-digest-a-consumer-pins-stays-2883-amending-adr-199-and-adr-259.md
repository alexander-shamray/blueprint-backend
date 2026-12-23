# ADR-371 — A conformance image outlasts the prune's window, so a digest a consumer pins stays (#2883), amending ADR-199 and ADR-259

**Decision.** `tools/ci-cost/ghcr_prune.py` keeps a version of a conformance
image touched within `CONFORMANCE_KEEP_DAYS`, where every other image of the
matrix has `KEEP_DAYS`. A package is a conformance image's when its name ends in
`CONFORMANCE_SUFFIX`, and the suite holds that to be exactly the matrix legs
built from a `tests/*.Conformance.Tests/Dockerfile`. The rest of
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)'s
rule is unchanged. Each suite's README tells its consumer how long a digest
lives and to copy one it means to keep longer.
**Why.** A conformance image is run from another repository, which pulls `main`
or a digest
([ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)),
and one that pins the digest does so to take a new suite on purpose.
No rollout names it and nothing here records the pin, so the prune judged it by
a window chosen for images this repository rolls, and a pinned
`payments-conformance` answered `manifest unknown` within weeks (#2883). A tag
kept for good, as
[ADR-279](ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)
gives the alert rules, needs a version to carry: the suites have none, so it
would name every build and the prune would never remove one. A sentence in the
README alone would leave a consumer weeks to move, on a schedule it does not
set.
**Consequences.** The pin is still unrecorded, so a consumer that stays past the
window may lose its build with the same `manifest unknown`, and nothing warns
it. The window opens at the push, not at the pin, so an older digest has less of
it left. Each conformance package keeps months of builds, most of them differing
in a dependency bump alone, and every run lists them all and reads the manifests
of the tagged ones. A digest already deleted does not come back. A suite
published under another suffix, or an image that takes this one without being a
suite, fails the prune's own tests.

**Amends**
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md),
whose `KEEP_DAYS` is no longer every image's window, and
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md),
whose pinned digest now has this window.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
