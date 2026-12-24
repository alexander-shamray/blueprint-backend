# ADR-342 — What a pull request's own run skipped runs on its merge commit before it lands, and each new red main is recorded on one tracker (#2706), amending ADR-155, ADR-196 and ADR-197

**Decision.** `.github/workflows/main-red-guard.yml` runs on a dispatch on
`main`, and refuses another ref, for a pull request's reviewed head just before
it lands: `/ship` step 6 starts it through `main-red-guard.sh` and lands only on
its green. On the merge commit it runs the stages where the pull request's own
run answered `code` false, and the check of each recurring cause in
`.github/main-red-guard/causes.json` whose paths the pull request touches; where
neither applies it passes at once. A head pushed after a pass runs it again,
over what changed since ([the pipeline gate's README](../../../.github/pipeline-gate/README.md)
has the rule). The stages are `ci.yml`'s own, which the guard calls with the
merge commit as `ref`. On that call `!inputs.ref` keeps out `publish-images` and
the jobs that run on every pull request and that no stage needs, and the jobs
kept to a push or a pull request, `publish-packages` among them, stay out by
that condition, so it signs and pushes nothing. A pull request from a fork is
refused before its code is checked out. The guard is no required check.
`main-red.yml` runs `.github/main-red/record.sh` for each `main is red` issue it
files, and not for a comment on one already open, so each new red `main` is a
record on the open *Red main tracker*. Where
[ADR-155](ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md)
says a red `main` files an issue, read: and a record; where
[ADR-196](ADR-196-a-cancelled-push-run-on-main-is-red-unless-a-newer-run-replaced-it-1871-amending-adr-155.md)
says `file` holds no checkout and no `actions` read grant, read: no `checks`
read grant, since the recorder reads the run's jobs and logs; where
[ADR-197](ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)
says `publish-images` runs on a push or a dispatch on `main`, read: but not when
the guard calls the file.
**Why.** A pull request that changes nothing a stage reads, as most documents,
workflows and harness files are, skips the stages, and the push run on `main`
does not, so what only a stage sees turned red after the merge, where it stops
every other landing and is answered by a revert. Running the stages on every
push of such a pull request would spend on each review round what the skip
saves; at the merge it costs one run unless the head moves. Calling `ci.yml`
rather than copying its stages leaves one list of them: a job added behind
`code` is the guard's as soon as it is `main`'s. A record per red `main` is what
shows that a cause recurs, which the closed issues, read one at a time, do not.
**Consequences.** A landing that skipped the stages now waits for them, about as
long as a push run on `main` takes, and a flake there is a red guard that stops
the landing until it is run again. The stages are asked again of a change the
filters say no stage reads, so most of these runs will find nothing; that is the
price of not trusting the filters alone. GitHub starts a called workflow only
where the caller grants all that any of its jobs asks for, a skipped one
included, so the guard's `ci` job names the grants that publish and sign. No job
that checks the merge out holds one: `ci.yml` grants `contents: read` alone and
a job that needs more names it, and the suite refuses a write grant beside such
a checkout. `publish-images` checks out `main` and not the merge, and without
its new term each guard run would build, push and sign `main`'s images again,
which is why `pipeline-gate images` holds the term. The merge's code runs on
`main`'s ref, where a job may by default save to the cache every later run
restores. So the guard sets `cache-mode: read`, which caps the workflow it
calls: GitHub gives those jobs a cache token that restores and does not save.
CodeQL's `actions/cache-poisoning/poisonable-step` reads the trigger and not
that key, so it reports the path all the same and its check stays red until the
owner dismisses the alerts. Whose code the guard runs is still bounded by who
may write a branch, as in ADR-197, whose revisit trigger holds here. The guard
tests the merge GitHub last built, so a pull request landing between its green
and this one's landing is still first tested with it on `main`. Nothing but
`/ship` starts it, so a landing by hand, and a Dependabot pull request's, skips
it. A dispatch starts only a workflow the default branch holds, so its first
live run follows the merge that brings it.

**Amended by
[ADR-383](ADR-383-the-codeql-query-for-a-poisonable-cache-is-off-and-pipeline-gate-holds-cache-mode-2938-amending-adr-342.md)**:
the query no longer runs, so no alert waits for the owner, and `pipeline-gate
cache-mode` holds every such workflow to the key. This record is otherwise
unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
