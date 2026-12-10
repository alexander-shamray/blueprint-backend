# ADR-310 — The managed gates job posts its verdicts as commit statuses, and the red-main alert watches a workflow ahead of the sync that brings it (#2647, #2648), amending ADR-155 and ADR-197

**Decision.** One job may hold a write grant beside a checkout of a pull
request's branch: the `gates` job of `.github/workflows/gates.yml`, while
`.harness/manifest.json` lists that file, holding `statuses: write` and no
other write grant. `pipeline-gate grants` admits that shape alone, and refuses
it in another file, another job, an unmanaged copy or beside a second write
grant, as
[ADR-197](ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)
does. `main-red.yml` may watch a workflow ahead of the harness sync that brings
it: `pipeline-gate alerts` admits a watched name that no workflow carries where
its `AWAITED_WORKFLOWS` names it with the file it arrives as, and that file is
neither in the tree nor in the manifest. Its one entry is `Cache cleanup`,
`cache-cleanup.yml`. Every other name is held both ways, as
[ADR-155](ADR-155-a-red-push-run-on-main-files-a-tracker-issue-and-is-reverted-before-it-is-fixed-1450.md)
says.
**Why.** Blueprint-harness 89c51c2, sync pull request #2645, has the `gates`
job post each gate's verdict on the head as a commit status of the gate's name,
in place of a concluding job whose legs checked nothing out, and adds
`cache-cleanup.yml`, which runs on a push to `main`. Both files are managed, so
this repository changes neither but by a sync, and the sync's own
`pipeline-gate` was red on both. The grant writes a commit status and nothing
else. The job runs the base commit's judges, and the head's code only as the
bootstrap judge a gate's README states, where it has one, for a base that
carries no copy of that gate; the head's suites run in `gate-suites`, which
holds no write grant.
Keeping ADR-197 whole would mean refusing the payload's design for every target
rather than this one's, where the payload's own suite reads every step of the
job for head code. A red cleanup run is a red `main`, since eviction then takes
`main`'s live caches, so the workflow is watched, not exempted. Listed ahead,
the name matches nothing before the sync, harmlessly, and is watched from the
sync's first push on; with neither change, `main` is red either before the sync
or after it.
**Consequences.** A branch's code that reached the job's token could mark a
required gate green on its own head. Reaching it takes a workflow edit, as
ADR-197's consequences say of every grant, or a base with no copy of a gate,
which `main` is not, and the real control is still who may write a branch;
ADR-197's revisit trigger holds for this grant too. The drift gate, not this
check, keeps the job what the payload says: the check reads the file's name, the
job's key and its grants, not its steps. Once the sync lands, the `Cache
cleanup` entry is inert and is owed a pull request that removes it; until then
the alert's guard against a mistyped name is off for that one name, and a sync
that never comes leaves a watched name with no workflow and no error.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
