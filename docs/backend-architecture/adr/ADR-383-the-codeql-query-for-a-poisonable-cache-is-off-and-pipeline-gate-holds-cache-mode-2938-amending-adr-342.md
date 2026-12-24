# ADR-383 — The CodeQL query for a poisonable cache is off, and pipeline-gate holds cache-mode (#2938), amending ADR-342

**Decision.** `codeql.yml` excludes one query,
`actions/cache-poisoning/poisonable-step`, for the whole repository, and
`pipeline-gate cache-mode` takes its place: a workflow that can run a pull
request's code on `main` sets `cache-mode: read`, and none of its jobs sets
another mode ([the pipeline gate's README](../../../.github/pipeline-gate/README.md)
has the rule). Every other query stays, the rest of the cache-poisoning family
among them. Where
[ADR-342](ADR-342-what-a-pull-requests-own-run-skipped-runs-on-its-merge-commit-before-it-lands-2706.md)
says the query's check stays red until the owner dismisses the alerts, read: the
query does not run, and the gate holds the key it could not read.
**Why.** The query reads the trigger and not the key, so each step added to a
job `main-red-guard.yml` calls was a new `high` alert on a path the key had
closed, and the owner dismissed each by hand. An alert that is always false
teaches its reader to dismiss the next. The jobs write no cache another way: on
that call they hold `packages: read` at most, so the sign-in to the registry
reads the layer cache and cannot push to it, and the build names a
`--cache-from` and no `--cache-to`. Excluding the path of `ci.yml` instead would
have cost every other query on it.
**Consequences.** Of a step that runs a pull request's code beside `main`'s
cache, no query says so now and the gate alone does. It reads less than a
data-flow query: the workflows' own text, and not what a script or an action
they run fetches. It
counts what it cannot read as such code, so a harmless checkout in an unusual
form is asked for the key too. The key governs the Actions cache alone; a
registry used as a cache is closed by the grants of the jobs that run the merge,
which the guard's suite, `test_main_red_guard.py`, holds to no write. Once
CodeQL reads the key, the exclusion and the subcommand go together.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
