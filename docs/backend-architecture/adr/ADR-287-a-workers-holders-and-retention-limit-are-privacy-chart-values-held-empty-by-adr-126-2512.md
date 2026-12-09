# ADR-287 — A worker's holders and retention limit are Privacy chart values, held empty by ADR-126 until the commit that reads them (#2512), amending ADR-126, ADR-127 and ADR-276

**Decision.** **Privacy's chart names a worker's holders by
`privacy.workerResponders`, which it ships empty, and their retention limit by
`privacy.workerRetentionLimit`.** Each holder renders
`Privacy__WorkerResponders__<i>` under the rules the customer's set renders
under, and an empty set renders nothing. Once a holder is named the limit is
required, zero for none, and renders `Privacy__WorkerRetentionLimit`; a limit
with no holder named is refused, as the host refuses one over zero at start.
**The `privacy-api` descriptor holds `privacy.workerResponders` empty** under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
a third path beside `notifications`' two, until
`31f75fd85396497e0bc64ebcfb8a92b0b3de0220`, the last commit of the pull request
that added the subject kind. The limit is not held: alone it fails the render.
**Why.**
[ADR-276](ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)
left both settings out of every chart until a hold could name a commit on
`main` that reads them, since a replica from before it takes a worker's open
request for a customer's and, on a reissue, asks the customer's holders to
erase. That commit now exists. The tip is named rather than the pull request's
first commit because that one changed only the messaging gate. The render
requires the limit because it is the adopter's reading of the law
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)), and
a zero nobody chose would leave a holder that truthfully keeps an employment
record missing on every request.
**Consequences.** **The first worker's holder is named in a second rollout**,
once a release from the subject kind onward is the stable track, and
[ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)
then refuses a rollback across it. **Only the render requires the limit**: the
host reads an absent one as zero, as ADR-276 has it, so a deployment that sets
the keys outside the chart gets none unasked. The render checks the limit's
form and not its bound: one past `ErasureRequest.MaxRetentionLimit` renders,
and the host refuses to start on it.

**Amended by
[ADR-289](ADR-289-an-unset-workers-retention-limit-is-refused-at-start-once-a-workers-holder-is-named-2584-amending-adr-287.md)**:
the host requires the limit too once a worker's holder is named, and refuses to
start without it, so the render is no longer the only check.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
