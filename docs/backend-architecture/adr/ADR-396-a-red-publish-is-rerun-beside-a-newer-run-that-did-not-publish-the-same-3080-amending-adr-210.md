# ADR-396 — A red publish is rerun beside a newer run that did not publish the same (#3080), amending ADR-210

**Decision.** `.github/pipeline-gate/rerun_red_run.py` stands down for a newer
push run on `main`, as
[ADR-210](ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)
says, only where the red run owes no publish. Each job of its first attempt
that did not pass and whose name starts `publish-` is owed until some newer run
has a job of the same name that passed, with a step named `Push …` and every
such step passed. One job still owed, and the run is rerun and filed as
ADR-210 has it for a run with no newer one. A newer run whose job of that name
has not finished, or whose jobs cannot be read, pays nothing. Where the first
attempt's own jobs cannot be read beside a newer run, it is filed at once and
not rerun. A publishing job or step added to a workflow a push to `main` runs
keeps those two names, and `test_rerun_red_run.py` holds each `docker push` and
`nuget push` there to it; a job that publishes by another command is added to
what that test looks for. A step that gives an image already pushed a second tag
publishes nothing new and keeps a name of its own; the test names each.
**Why.** ADR-210 stands down because the newer run tests a later head, which
answers for a red test and not for a red publish. `publish-images` and
`publish-packages` are path-filtered, so a newer run that touched another
service does not publish what the red one failed to: the image or the package
never went out, no issue was filed, and `main` read green. The push steps are
read as well as the job, because an image leg whose filter is false passes with
its push skipped. The other reason ADR-210 gives, that a rerun would cancel the
newer run, does not hold for `ci.yml`, the one workflow that publishes: each
push run on `main`, and each rerun, has a concurrency group of its own. A late
rerun does not move an image's `main` tag back
([ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)).
**Consequences.** `gh run rerun --failed` reruns every failed job, so a test
that was red beside the publish, and that a newer push has since fixed, is red
again and files an issue for a `main` that is green; a person closes it once
the publish is accounted for. The retry workflow of
[ADR-356](ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)
judges a job by its name alone, so where the runner or the network made the
publish red it can close that issue with the publish still owed.
`publish-packages` skips the push of a package set the commit did not change, so
a newer run that pushed only some of the sets pays nothing and the red one is
rerun though it may not have needed it. Two runs in a row red on one leg are
each rerun. A publishing job **skipped** because a job before it failed is not a
red publish, and is still dropped beside a newer run. Reading the newer runs
costs one API call or two for each, and only when a publishing job is red.

**Amended by
[ADR-400](ADR-400-a-skipped-publish-is-owed-by-the-filters-its-push-matched-3102-amending-adr-396.md)**:
a publishing job skipped because a job before it failed is owed too, for the
path filters its push matched.

**Note, 2026-12-27.** The retry workflow no longer judges a job by its name
alone: the note of this date in
[ADR-356](ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)
says what it asks for.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
