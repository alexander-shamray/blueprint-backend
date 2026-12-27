# ADR-126 — The rollout keeps a values path empty while either track serves a revision older than the one its descriptor names (#1059)

**Decision.** **Where a value makes a release write rows its earlier
revisions misread, the rollout refuses that release while the value names
anything and either track serves a revision older than the one that reads
them.** The path and that revision are declared once, in the release's canary
descriptor, as `emptyUntil`. Before a rollout changes the cluster, `deploy.yml`
asks `canary.py empty-until` which paths the dispatched release keeps empty,
and for each one whose revision is not an ancestor of both the stable track's
and the tag's, holds the values the release will be installed with, read as
[ADR-125](ADR-125-a-value-two-releases-are-each-given-is-held-equal-before-either-rolls-1042.md)
reads them, to an empty value through `canary.py values-empty`. Today the one
path is `push.apps` on `notifications`, at the last commit of the pull request
that added push deliveries, which reached `main` with the rest of it: a worker
of an earlier revision claims every pending notice with no channel filter, so
it would claim a push notice and send it as mail.
`canary.py`'s check 15 holds the workflow to the comparison
(`deploy/canary/README.md`).

**Why.** A canary runs the candidate's workers beside the stable track's for
every rung, against one table, so a row the new revision writes is claimed by
whichever worker reaches it first. [§7.4](../07-persistence.md)'s
expand-and-contract keeps the schema readable by the version before, and says
nothing of a row that version reads wrongly. The rule had been a sentence in
[Appendix E](../appendix-e-reference-domain.md)'s `Push__Apps` row, which
nothing held: an operator naming an app in the release's values before
upgrading would have sent each event's mail twice and its push never. The
alternatives were rejected. A worker that writes push notices only once its
peers are known to be new needs a cluster-wide view the worker does not have.
A refusal read from the source tree of each track names a file the next
refactor moves, while a commit on `main` is never rewritten.

**Consequences.** **The first app is named in a second rollout, not the
first**: the release that adds push deliveries rolls with the list empty, and
the list is stated once that release is the stable track. A deployment that
already names an app empties it by hand in both releases before the upgrade,
since a rollout keeps the values it finds and ADR-125 refuses either one while
the two lists differ, and device registration pauses for that window. **The same
refusal holds a rollout back across the revision**: a tag older than it, with
an app named, is refused, so the release one rollback returns to also reads
push notices. It does not see rows already written: a list emptied by hand and
then a rollout to an older tag leaves pending push notices for that older
worker to claim. A revision named that is not a commit in the checkout fails
the step rather than passing it, and a path the values do not hold is refused
as misspelt rather than read as empty.

**Amended by [ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)**,
which refuses a tag older than the revision while the stable track serves it
or later, so the rows already written that this record's refusal does not see
are never left for an older worker.

**Amended by
[ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)**,
which adds `sms.baseUrl` on `notifications` as a second path, for the reason
`push.apps` is the first: an earlier worker claims an SMS notice as mail.

**Amended by
[ADR-287](ADR-287-a-workers-holders-and-retention-limit-are-privacy-chart-values-held-empty-by-adr-126-2512.md)**,
which adds `privacy.workerResponders` on `privacy-api`: an earlier replica takes
a worker's erasure request for a customer's.

**Amended by
[ADR-297](ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)**,
which adds `sms.fallback.baseUrl` on `notifications` as a third path: an
earlier worker ends a text handed to the second provider on the first's word.

**Amended by
[ADR-340](ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)**,
which adds `jurisdiction.tax.rates` on `ordering-api`: an earlier replica
places an untaxed order, and amends a taxed line without moving its tax.

**Amended by
[ADR-346](ADR-346-what-an-order-is-charged-beside-its-goods-is-a-chart-value-the-rollout-holds-empty-2493.md)**,
which adds `pricing.delivery.charges` on `ordering-api`: an earlier replica may
add a charged order up without its charges.

**Amended by
[ADR-348](ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)**,
which adds `pricing.service.baseUrl` on `ordering-api`: an earlier replica
asks no service, so it places the order without its charges and its discounts.

**Amended by
[ADR-352](ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)**,
which moves the revision `pricing.service.baseUrl` waits on: a replica from
before it may ask a service and still reserve nothing.

**Note, 2026-12-27.** `main`'s history was rewritten once, on this day
([ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)):
every revision a descriptor names was moved to its counterpart, so each is again
a commit of `main`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
