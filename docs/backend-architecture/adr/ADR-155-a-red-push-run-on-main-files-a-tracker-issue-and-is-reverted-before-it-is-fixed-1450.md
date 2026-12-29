# ADR-155 — A red push run on main files a tracker issue and is reverted before it is fixed (#1450)

**Decision.** `.github/workflows/main-red.yml` runs on `workflow_run` for every
workflow a push to `main` runs, each named in its list, and when a push run of
one ends `failure`, `timed_out` or `startup_failure` it files an issue titled
`main is red: <workflow>`, labelled `bug`, `high` and `code`, or comments on the
open one with the run's URL and head commit. `pipeline-gate alerts` fails CI on
a workflow pushed on `main` that the list does not name, and on a listed name
that no such workflow carries. A red `main` is reverted first and fixed forward
second: the pull request that turned it red is reverted with
`git-revert-pr.sh`, and the revert lands before any fix.
`docs/change-locality.md` §6 states that and the rest of the merge rules as
working rules. Auto-merge is not used while the ruleset requires no status
check: with nothing to wait for it would merge before CI had run, so `/ship`'s
own wait on the checks stays the gate.
**Why.** Several agents' pull requests are open at once, and requiring a branch
to be up to date with `main` before it merges made every merge force every other
open pull request to rebase by hand, so the ruleset now allows only rebase
merges and no longer requires it. A pull request is then tested against `main`
as it stood at its last run, not the one it lands on, and two that are green
on their own can be red together; the push run on `main` is the first run that
tests them together. A red push run told only the notification of whoever
pushed, which is read once, where an issue stays open until somebody closes it
([ADR-111](ADR-111-a-red-object-storeyml-run-files-a-tracker-issue-or-comments-on-the-open-one-988.md)'s
argument). Revert before fixing, because a fix forward takes as long as it
takes, and every branch cut from a red `main` meanwhile inherits the red; a
revert restores the last green tree in one known step, and the `PR:` trailer
makes it mechanical. The list is named because `workflow_run` matches a
workflow by its name, and a name nothing carries matches nothing without an
error, so a workflow added or renamed would go red on `main` unheard.
**Consequences.** The checks that read a pull request's body or commit range —
the locality, closure, commit and comment gates and the `commits` job — have no
subject on a push and are not run again after a merge. Four judge a property
of one pull request that a second merge cannot change; the `commits` job's can
change, since commits replayed onto a newer `main` may no longer build one by
one, and `git bisect` may meet one that does not compile. That is accepted,
because the head is built on `main` and a revert takes the whole pull request.
The `packages` job's version step is pull-request-only too, and two pull
requests raising one version both pass it; the feed refusing the second push on
`main` is the backstop
([ADR-150](ADR-150-the-assistant-packages-version-rule-is-checked-on-the-pull-request-and-their-blocks-leave-the-shared-filter-1447-amending-adr-149.md)),
and that red push run is one this alert hears. A
`workflow_run` trigger fires only from the default branch's copy of the
workflow, so the filing step cannot run on a pull request; the gate holds its
list, and its first live run is the first red `main` after it merges. The issue
is closed by hand on a green push run. Whether dropping the up-to-date rule pays
is measured over its first two weeks in #1450, not here.

**Amended by
[ADR-194](ADR-194-auto-merge-stays-off-on-its-own-argument-1716-amending-adr-155.md)**:
the ruleset requires six status checks, so auto-merge is not kept off
for want of one; it stays off on ADR-194's own argument. This record is
otherwise unchanged.

**Amended by
[ADR-196](ADR-196-a-cancelled-push-run-on-main-is-red-unless-a-newer-run-replaced-it-1871-amending-adr-155.md)**:
a `cancelled` push run is filed too, unless a newer run replaced it or it has
no job, and one cancelled by hand owes no revert. This record is otherwise
unchanged.

**Amended by
[ADR-210](ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)**:
a red first attempt that no newer run on `main` stands in for has its failed
jobs rerun once, and is filed unless the second attempt passes or a newer run
replaced it; one whose newer runs cannot be read is filed at once. This record
is otherwise unchanged.

**Amended by
[ADR-310](ADR-310-the-managed-gates-job-posts-commit-statuses-and-the-alert-watches-a-workflow-ahead-of-its-sync-2647-2648.md)**:
a listed name no workflow carries is admitted where `AWAITED_WORKFLOWS` names
it and its file is neither in the tree nor in `.harness/manifest.json`, so a
workflow is watched ahead of the harness sync that brings it. This record is
otherwise unchanged.

**Amended by
[ADR-342](ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md)**:
each `main is red` issue filed is also a record on the *Red main tracker*, and
the stages a pull request's own run skipped run on its merge commit before
`/ship` lands it. This record is otherwise unchanged.

**Amended by
[ADR-356](ADR-356-a-red-main-is-tried-again-by-a-workflow-that-closes-its-issue-on-a-green-try-2819.md)**:
an open issue's failed jobs are tried again by `main-red-retry.yml`, which
closes it on a green try, but for the cases that record's notes give; any other
green push run is still a close by hand, but for the newer one they give too.
This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
