# ADR-356 — A red main is tried again by a workflow, within a bound, and that workflow closes the issue on a green try (#2819), amending ADR-155 and ADR-210

**Decision.** While an issue `main-red.yml` filed for a red push run on `main`
is open, `.github/workflows/main-red-retry.yml` tries that workflow again. It is
the harness's managed file, as is the `.github/main-red/retry.sh` it runs, and a
harness sync brings both. A try reruns the failed jobs of the workflow's newest
push run on `main`, on the same commit. An issue has three tries, 15, 30 and 60
minutes after the attempt before each ended, which `WAITS` in that script holds,
and each is a comment on the issue before it starts. Where a try passes, the
workflow closes the issue, with a `Cause:` line naming the jobs and steps that
were red. Where [ADR-155](ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md)
says the issue is closed by hand on a green push run, read: by this workflow on
a green try, and by hand on any other green, or by the pull request that closes
it. [ADR-210](ADR-210-a-red-first-attempt-of-a-push-run-on-main-is-rerun-once-and-files-only-when-the-second-attempt-is-red-too-2018-amending-adr-155.md)'s
one rerun before the filing stays, and these tries come after it: a red `main`
is rerun once unfiled, then up to three times filed. Revert first is unchanged,
and neither a revert nor a fix waits for a try.
**Why.** ADR-210's rerun starts within minutes of the red, so it falls inside
the same outage when an outside service is down for longer. On 2026-12-15 Maven
Central did not answer, both attempts of `Compose` were red and filed #2810, and
`main` stayed red, stopping every `/ship` at step 6, until the owner reran one
job by hand. Waits that grow outlast such an outage without a person, and the
bound keeps a real break from being rerun until it happens to pass. The tries
are counted on the issue because one writer then holds the count, and whoever
opens the issue reads what was tried. The newest run is the one tried because an
older one tests a commit `main` has left, and rerunning it could cancel the
newer.
**Consequences.** A green try says that the same commit passed later, not why it
was red, so the `Cause:` line calls an outage, a runner or a flake what may be a
fault that shows only sometimes. The record on the *Red main tracker*
([ADR-342](ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md))
is what still shows one that comes back. A try is not noted on the flaky tests
tracker, as ADR-210's rerun is; the issue alone keeps it. A real break costs up
to three more runs of its failed jobs, and a runner is held while a try is owed,
a concurrent job slot and not minutes in a public repository. A try is an
attempt past the first that the bot started, so `main-red.yml` neither reruns
nor files it, as ADR-210 has it. A red past the last try, a green that no try
made, and an issue naming no push run on `main` stay a person's. Until the sync
that brings the workflow lands, nothing tries again and no workflow closes the
issue. Both files are changed in the harness and not here, so a bound moved
there is a record owed here.

**Note, 2026-12-23.** A green try does not close every issue. While a red run
that no push started stands, whether the issue records one or it is the
workflow's newest completed scheduled or dispatched run, `retry.sh` comments
`Left open:` and leaves the close to the owner: the try cleared the push run
alone.

**Note, 2026-12-24.** From the harness sync that brings a `retry.sh` whose
`EVENTS` names them, an issue naming a scheduled or dispatched run on `main` has
the same tries, on the workflow's newest run of that event, and is no longer a
person's for naming no push run. Only a run that the runner or the network alone
made red is tried: one red at a step of its own wants its revert or its fix. A
dispatched run is not tried once a newer commit has run, since it may have
deployed and would go back over that commit's. A green try closes the issue
unless a red run of another event stands, a push run's included, as the note
above has it for a push run's issue. Where each red job of such a run is green
at the same commit in another run of the workflow, `retry.sh` says so on the
issue and sets `agent-skip`, so that no night launches a fix or a revert of a
commit nothing is wrong with. It sets the label once an issue, before it has
said that no try is left and only while no red of another event stands. It takes
the label off, for good, once such a red stands or a run of the issue's event is
red for more than the runner or the network. While `main-red.yml` files issues
for push runs alone, none of its issues names such a run.

**Note, 2026-12-25.** From the harness sync that brings a `retry.sh` holding
`newer_green`, a green that no try made is not always a person's. The script
closes a push run's issue on the workflow's newest push run, where that run is
newer than the one the issue names and green, and the runner or the network
alone made each red push run from the named one on red, in every attempt. The
green run's commit must contain each red one's, each job red in them must have
passed in it, and each of its jobs must have ended green or skipped. A cancelled
run counts as red here even where a newer run replaced it, so one cut at a step
of its own, or with no job, leaves the close to a person. So does a red of
another event that stands, an issue the script closed or left open before, and a
named run past the push runs the script lists. The named run is always judged; a
later one that was red and is green now is judged only where a `Red again`
comment on the issue names it. The close carries a `Cause:` line naming the red
jobs and steps. Any other green that no try made is a person's as before, and
where ADR-155 says so of any other green push run, it is read with this
exception.

**Note, 2026-12-27.** The note above is short of two conditions that
`newer_green` holds since the harness syncs that brought them. Each step the red
run left undone, one it failed at or never reached, must be in success in the
newer run, since a job passes too with its publish skipped by a path filter. And
a job the red run skipped because one it needs was red must be in success in the
newer run, unless the green push runs show it skipped on every push. Either one
unmet leaves the close to a person. So where
[ADR-396](ADR-396-a-red-publish-is-rerun-beside-a-newer-run-that-did-not-publish-the-same-3080-amending-adr-210.md)
and
[ADR-400](ADR-400-a-skipped-publish-is-owed-by-the-filters-its-push-matched-3102-amending-adr-396.md)
say that the retry judges a job by its name alone and can close an issue with a
publish still owed, that is no longer so. `docs/harness/working-rules.md`, *CI*,
states the whole rule.

**Note, 2026-12-29.** From the harness sync that brings a `retry.sh` whose green
try asks `newer_green` too, a red run of another event is not the only one that
keeps an issue open after a green try. A try speaks for the run it reran, so
where the issue's own red run is another one, or a `Red again` comment names
another, those reds need an answer as well. The green that must answer is the
run tried, or the event's newest run where one of those reds came after the run
tried. It answers under the conditions the two notes above give for a newer
green push run, and here for a scheduled or dispatched run's issue too. Where it
answers for every red, the script closes the issue; where it does not,
`retry.sh` comments `Left open:`, naming the runs, and the close is the
owner's. An issue the script closed and a person reopened stays that person's
after a green try too.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
