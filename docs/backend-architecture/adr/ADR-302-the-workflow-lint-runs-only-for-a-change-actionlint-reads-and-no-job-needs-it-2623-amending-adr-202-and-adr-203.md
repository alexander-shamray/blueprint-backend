# ADR-302 — The workflow lint runs only for a change actionlint reads, and no job needs it (#2623), amending ADR-202 and ADR-203

**Decision.** In `ci.yml`, `workflow-lint` needs `changes` and runs only where
its `workflows` output is not `false`: that filter selects
`.github/workflows/**`, `.github/actions/**`, actionlint's configuration at
`.github/actionlint.yaml` or `.yml` and `.github/workflow-lint/**`, so
a pull request or a push to `main` changing none of them skips the job, and a
dispatch, whose filter never runs, lints. No job needs `workflow-lint`, so
`stage-gate` needs the two stages and the other three sub-minute gates.
`pipeline-gate lint` holds the filter to what actionlint reads, the job's
condition to that one term and every job's `needs:` free of the lint. Where
[ADR-202](ADR-202-the-build-and-test-stages-start-beside-the-sub-minute-gates-1954-amending-15-1.md)
says `stage-gate` needs all four gates, read three; where
[ADR-203](ADR-203-the-four-sub-minute-gates-are-required-checks-on-main-1959-amending-adr-202.md)
says the four carry no `if:`, need nothing and never skip, read:
`workflow-lint` needs `changes` and skips, and is still required; and where it
says an outage of the actionlint download holds every merge, read: every
merge of a change the filter selects.
**Why.** actionlint reads only those paths, yet the job ran on
every pull request and every push, a billed minute each on a private
repository and a runner slot on any. A required check whose job its own `if:`
skips reports as skipped, which the ruleset reads as passing and `/ship`'s
wait admits, so it never waits as expected. Skipping each step instead, the
form the stages use, keeps the job and its billed minute. And a skip passes
down every `needs:` chain, so a `stage-gate` that needed the lint would have
skipped `images`, `packages` and the publishing jobs for every change
actionlint does not read.
**Consequences.** A red lint no longer holds back `stage-gate` or what needs
it. On a pull request the required check still holds the merge; on `main`, a
lint that fails there — two changes that lint clean apart and not together, or
the actionlint download failing — reddens the run, which the red-main alert
reads, without stopping the publishing jobs. ADR-203's argument that a
required name is safe because its job never skips now rests on the filter for
this one: a workflow change it misses merges unlinted, which is what
`pipeline-gate lint` is there to refuse. The lint starts once `changes` has
answered, not with the run, and a failed `changes` skips it, though `changes`
is itself a required check.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
