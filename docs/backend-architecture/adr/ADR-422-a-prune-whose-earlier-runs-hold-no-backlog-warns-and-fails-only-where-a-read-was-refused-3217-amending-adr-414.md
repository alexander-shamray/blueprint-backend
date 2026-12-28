# ADR-422 — A prune whose earlier runs hold no backlog warns, and fails only where a read was refused (#3217), amending ADR-414

**Decision.** A `--delete` run of `tools/ci-cost/ghcr_prune.py` that leaves more than `MAX_DELETES` versions, and gets
no earlier figure to compare with, ends by why it got none:

- **A read was refused.** The listing of the earlier runs, or the jobs or the log of any run tried, was refused. The
  run exits 1.
- **The runs hold none.** Every run tried was read, and none printed a whole backlog, or its log has expired (HTTP 410).
  The run passes with a warning annotation, as it does where the schedule has no run old enough.

**Why.** [ADR-414](ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md)
failed both alike. A refusal usually has a cause somebody can act on, such as a changed token, permission or `gh`, and
then the runs that follow are refused too. Nobody can act on a run that ended before it printed its backlog, or that ran
before that line was changed. Only later runs mend that, so a red one is again the signal nobody reads that ADR-414 was
made to end.
**Consequences.** A backlog may grow unjudged until one of the runs tried holds a figure, and only the annotation says
so. An outage that outlasts the retries is a refused read too, and that red clears by itself. If the line a run prints
and the one a later run looks for ever part, every run passes with that warning. The suite, which reads a run's own
report back, is what stands against it. One refused read among runs that hold no figure still fails the run, though the
refused one may have held none either.

**Amends**
[ADR-414](ADR-414-a-prune-behind-its-cap-fails-only-where-its-backlog-has-grown-over-two-days-3186-amending-adr-391.md),
which failed a run whenever the runs it tried gave no figure.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
