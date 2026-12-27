# ADR-400 — A skipped publish is owed by the filters its push matched (#3102), amending ADR-396

**Decision.** A publishing job that a red push run on `main` skipped counts as a
publish that run owes, as a failed one does under
[ADR-396](ADR-396-a-red-publish-is-rerun-beside-a-newer-run-that-did-not-publish-the-same-3080-amending-adr-210.md),
where the push matched a path filter the job publishes for. `ci.yml`'s `changes`
job keeps the names of the filters each push matched in an artifact,
`changed-filters`, and `.github/pipeline-gate/rerun_red_run.py` reads it when
`publish-images` never became its legs or `publish-packages` was skipped. The
first then owes, for each matched filter its matrix names, every leg of that
filter; the second is owed whole when a filter its `if` reads was matched. A
newer run pays for a filter only where all of that filter's legs passed and
pushed, and one run must hold them all. A list that is missing or cannot be read
owes the job whole, which no newer run can pay for `publish-images`, so the red
run is rerun. The matrix and the `if` are read from the `ci.yml` the watcher
checked out, `main`'s newest, and `filter` stays the first key of each matrix
entry, since GitHub names a leg by its values in order;
`test_rerun_red_run.py` holds the names and that order.
**Why.** ADR-396 left this out: with a test red, both publishing jobs are
skipped behind it, and a newer green run that touched another service published
something else, so the image never went out and `main` read green. The API does
not say what such a job would have pushed. A skipped `publish-packages` reads
the same whether a red job or its own filters skipped it. No filter skips
`publish-images`, but skipped whole it is one job under its bare name, with no
leg to say which images were due. What the push matched is known only inside the
run, so the run has to keep it. Owing every skipped publish was rejected,
because nearly every red run has one, and ADR-210's reason to stand down would
be gone for a push that publishes nothing. Reading the filters' outcome out of
the job's log was rejected as well: its wording is the action's, and no test
here could hold it.
**Consequences.** Every push run on `main` keeps one more small artifact. The
newer runs' jobs are read for a skipped publish that is owed as well as for a
red one, at the cost ADR-396 gives. A red test whose commit also owed a publish
is now rerun beside a newer run, so one that a newer push has fixed is red again
and files an issue for a `main` that is green, more often than under ADR-396; a
person closes it once the publish is accounted for. A run from before this
change kept no list, so beside a newer run it is rerun. A filter whose legs two
newer runs pushed between them is not paid. `publish-packages` is still judged
whole, as ADR-396 says. The retry workflow still closes an issue by job name
alone, as that record also says.

**Note, 2026-12-27.** The retry workflow no longer judges a job by its name
alone: the note of this date in
[ADR-356](ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)
says what it asks for.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
