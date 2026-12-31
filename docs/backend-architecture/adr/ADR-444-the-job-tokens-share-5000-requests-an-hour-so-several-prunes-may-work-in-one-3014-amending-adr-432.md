# ADR-444 — The job tokens share 5,000 requests an hour, so several prunes may work in one (#3014), amending ADR-432

**Decision.** The hour's requests that a `--delete` run of `tools/ci-cost/ghcr_prune.py` asks for are counted against
5,000, not the 1,000 that [ADR-432](ADR-432-the-prune-also-starts-when-ci-ends-on-main-and-stands-down-for-the-hours-requests-3233.md)
gives. `RUN_REQUESTS`, `RESERVE` and `MAX_DELETES` stay as they are. The script goes on taking its decisions from what
GitHub says is left, and holds no limit of its own.
**Why.** ADR-432 took the figure of 1,000 without a job's own reading of it. Since then a run logs what `rate_limit`
answers its token. Seven runs on 2026-12-31, from 05:28Z to 07:43Z, were all given a limit of 5,000. The tokens do share
it: twice a run began at the figure the one before it ended on, at 441 used and at 396.

`RUN_REQUESTS` is what one run needs, whatever the limit is: its listing took about 230 to 265 requests on 2026-12-30
and 2026-12-31, and the rest leaves room for deletions above `RESERVE`. A higher one would only stop runs that can do
useful work. `RESERVE` is small beside 5,000, but it is reached only in an hour that is nearly spent.
**Consequences.** Several runs an hour do work, not about one. On 2026-12-30 five runs that started within an hour
deleted 2,000 versions. Runs go one at a time and a full one spends about 650 requests, so the hour's requests end the
work after at most about seven of them, or 2,800 versions. That is also what one bad rule can delete in an hour, where
ADR-432 counted on 400, so the time to stop it is shorter again. The variable `GHCR_PRUNE_SCHEDULED` stops both kinds
of run, and `MAX_DELETES` still bounds each one. A bound on the hour would need a rule of its own, which nothing here
adds.

The prune stands down only where other jobs and earlier runs have left fewer than `RUN_REQUESTS` of the 5,000, so a
green run that judged nothing is rare rather than usual. GitHub may change the limit, and only a run's log would show
it.

**Amends**
[ADR-432](ADR-432-the-prune-also-starts-when-ci-ends-on-main-and-stands-down-for-the-hours-requests-3233.md),
whose limit of 1,000 requests, and whose one working run an hour that followed from it, were wrong.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
