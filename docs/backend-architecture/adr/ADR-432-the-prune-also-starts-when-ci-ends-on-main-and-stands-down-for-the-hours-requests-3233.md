# ADR-432 — The prune also starts when CI ends on main, and stands down where the hour's requests cannot pay for it (#3233), amending ADR-391 and ADR-414

**Decision.** `.github/workflows/ghcr-prune.yml` starts a deleting run on its schedule and also whenever the `CI`
workflow ends a push run on `main`, whatever that run's conclusion. The variable `GHCR_PRUNE_SCHEDULED` opts both in.
The workflow's concurrency group lets one run go and one wait, and a newer run takes the waiting one's place.
`MAX_DELETES` stays as it was.

A `--delete` run of `tools/ci-cost/ghcr_prune.py` asks GitHub what is left of the hour's requests before it reads
anything. Below `RUN_REQUESTS` it stands down: it reads and deletes nothing, says so in a notice and exits 0. Before it
deletes it asks again, and deletes no more than leaves `RESERVE`.

The runs a push started count in the two-day comparison of
[ADR-414](ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md)
as scheduled ones do, both as the run that is judged and as the earlier run that gives the figure. A dispatched run
gives no figure, and a run that stood down hands over to the one before it. Up to `TREND_RUNS` runs are tried.

A red run that nobody dispatched files the tracker issue where none is open. Where one is, only a scheduled run
comments on it.
**Why.** [ADR-391](ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md)
left the cap and the schedule to the owner, and the schedule was then set to every two hours, which would delete 4,800
versions a day. GitHub starts scheduled runs at its own discretion: from 2026-12-26 to 2026-12-29 it started two to
four a day, and the backlog went from 8,646 to 9,288. A denser cron asks the same scheduler. The images are pushed by
`CI` on `main`, so its end comes as often as the backlog grows. A raised cap would do as much, but the cap is what
bounds the harm of one bad run.

The repository's job tokens share 1,000 requests an hour. On 2026-12-29 a run spent about 710: 310 pages of versions
and 400 deletions. A second run in the same hour would be refused part way, wait for the reset and be ended by its
job's time limit. Counting the new runs in the comparison follows from standing down: a scheduled run may be the one
that does, and with scheduled figures alone a busy week could leave none to compare with.
**Consequences.** About one run an hour does work, so a day of many merges deletes up to a few thousand versions, and
most of the runs that merges start end at once with nothing done. A green run is therefore no proof that the backlog
was judged: only a log that gives the backlog is. Where other jobs have spent over 400 of the hour's requests each
time a run asks, the prune never starts, and only its notices say so. The pages a run reads grow with the versions
kept, so `RUN_REQUESTS` has to be raised before they near it. One bad rule now deletes 400 versions an hour on a busy
day rather than 400 each time the scheduler starts a run, so the time to stop it is shorter; the variable still stops
both kinds of run.

**Amends**
[ADR-391](ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md),
whose cap only the schedule spent without a person asking, and
[ADR-414](ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md),
whose earlier figure was a scheduled run's.

**Amended by
[ADR-444](ADR-444-the-job-tokens-share-5000-requests-an-hour-so-several-prunes-may-work-in-one-3014-amending-adr-432.md)**:
the job tokens share 5,000 requests an hour, so several runs in one hour may do work.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
