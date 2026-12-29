# ADR-414 — A prune behind its cap fails only where its backlog has grown over two days (#3186), amending ADR-391

**Decision.** A `--delete` run of `tools/ci-cost/ghcr_prune.py` that leaves
more than `MAX_DELETES` versions compares the backlog it found with the one
found by the newest scheduled run at least two days old. It exits 1 where the
backlog has grown. A backlog that shrank or stayed level passes, and the log
gives both figures.

The earlier figure is read from that run's own log, and a run whose log gives
none, or left a package out of it, hands over to the one before. Where scheduled
runs that old exist and none tried gives a figure, or their listing is refused,
the run exits 1. Where the schedule has no run that old, the run passes with a
warning annotation. A run the opt-in variable skipped counts as no run. The cap
stays as it was.
**Why.** [ADR-391](ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md)
failed every run that left more than the next could delete, because one run
cannot see a trend. Once the schedule outpaced the pushes, that was red over a
backlog going down: 9,331 versions on 2026-12-26 and 7,628 two days later. A
signal that is red with nothing wrong is one nobody reads when something is.

The log already holds the figure, so the first run under this rule has one to
compare with. An artifact or a repository variable would be a second copy of it,
and the variable would need a grant to write that the job does not have.
**Consequences.** Growth is noticed up to two days after it starts, and a burst
of pushes that a later run would clear still fails the runs that follow it. A
backlog that never shrinks and never grows passes for as long as it lasts, and
only the log says so. What a run prints of its backlog is now read by later
runs, so a change to that line leaves two days of runs without a figure, and
those runs are red. After a pause in the schedule the comparison spans the
pause. The size of the cap is still the owner's.

**Amends**
[ADR-391](ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md),
whose run failed whenever it left more than the next could delete.

**Amended by
[ADR-422](ADR-422-a-prune-whose-earlier-runs-hold-no-backlog-warns-and-fails-only-where-a-read-was-refused-3217-amending-adr-414.md)**:
where no earlier run gives a figure, the run passes with a warning if all of them were read, and fails if a read was
refused.

**Amended by
[ADR-432](ADR-432-the-prune-also-starts-when-ci-ends-on-main-and-stands-down-for-the-hours-requests-3233.md)**:
the earlier figure may be that of a run a push started.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
