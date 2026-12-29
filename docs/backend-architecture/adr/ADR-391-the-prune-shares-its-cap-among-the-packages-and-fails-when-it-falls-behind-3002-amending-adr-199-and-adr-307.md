# ADR-391 — The prune shares its cap among the packages and fails when it falls behind (#3002), amending ADR-199 and ADR-307

**Decision.** `tools/ci-cost/ghcr_prune.py` still deletes at most `MAX_DELETES`
versions a run, and `within_cap` shares them among the packages in proportion to
what each has to lose, so every package with something to lose loses at least
one while they are fewer than the cap. Within a package the order is
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)'s:
images before what they name, oldest first. A `--delete` run that leaves more
than `MAX_DELETES` versions exits 1 with an error annotation that counts them.
A run that only reports is not judged by its backlog.
**Why.** The cap was one queue over every package, tagged versions first and
then by age. [ADR-307](ADR-307-the-compose-layer-cache-is-pruned-of-its-untagged-versions-2638-amending-adr-199-and-adr-200.md)
deletes the layer cache's untagged versions whatever their age, so they are the
youngest in that queue and stood behind every image's older ones: on 2026-12-22
the cache had 276 to lose, and on 2026-12-25 it had 1,119. Over the same days the
whole backlog went from 6,628 to 8,938 while every run deleted its 400 and
reported success, so nothing said the cap had stopped sufficing. A backlog the
next run can clear is ordinary; a larger one is what the cap's size has to answer
for.
**Consequences.** Sharing the cap deletes no more than before. While more is
pushed than a run may delete, the backlog still grows, the cache's with it, and
each scheduled run is red until the cap or the schedule changes. That choice is
left to the owner, because the cap also bounds what one bad run can destroy. A
large backlog that is shrinking fails too, since one run cannot see a trend.
An image package's untagged versions still wait for its own tagged ones, which
is what keeps a capped run from leaving a tag that no longer pulls. A small
package's few versions go sooner than their age alone would have them.

**Amends**
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md),
whose order across every package now holds within each, and
[ADR-307](ADR-307-the-compose-layer-cache-is-pruned-of-its-untagged-versions-2638-amending-adr-199-and-adr-200.md),
whose cache no longer waits for every tagged version of the other packages.

**Amended by
[ADR-414](ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md)**:
a run that leaves more than the next can delete fails only where its backlog has
grown over two days, or where a read that would say was refused, as
[ADR-422](ADR-422-a-prune-whose-earlier-runs-hold-no-backlog-warns-and-fails-only-where-a-read-was-refused-3217-amending-adr-414.md)
amends it.

**Amended by
[ADR-432](ADR-432-the-prune-also-starts-when-ci-ends-on-main-and-stands-down-for-the-hours-requests-3233.md)**:
the end of `CI` on `main` starts a run too, and a run stands down where the hour's requests cannot pay for it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
