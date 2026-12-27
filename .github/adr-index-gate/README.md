# The ADR index gate

**The claim: Appendix A's index holds one row per file under
`docs/backend-architecture/adr/`, in number order, each row's title the
file's own heading, no number taken by two files, and `.gitattributes` gives
the appendix `merge=union`.** That attribute is what lets two branches each
add an ADR without conflicting; this gate refuses what that lets through,
once a run reads both branches' ADRs.

## Why the appendix merges by union

Every ADR appends its row at the end of one table, so two branches that each
add one insert at the same line, and git conflicts on that whatever the rows
say. A conflicting pull request starts no `pull_request` workflow, so its
checks never appear (#2352). Generating the table would not have helped: two
generated tables still differ at the same line.

A union merge keeps both sides' lines, which is right for two appended rows and
wrong in two ways this gate refuses:

- **Two rows for one number**, when both branches took `highest + 1`. Both
  files are there too, so the gate names the two files, and the branch that
  would land second renumbers its own, as `.claude/commands/new-adr.md` says.
- **Rows out of order**, when a later number lands first. `--write` rewrites
  the rows from the files, in number order.

A row both branches edited is kept twice, once in each wording; the gate
names the row no file calls for.

**A run reads `main` as it was when the run started.** A pull request's run
is pinned to the merge it started on, and a branch need not be up to date to
merge, so where GitHub's merge applies the union, the second of two branches
that took one number can land on a green run older than the first one's
merge. Before the union, the conflict stopped that. Now `main`'s own push run
is what refuses it, as a red `main`, answered by the revert the working rules
give; the `--base origin/main` run *Ship checks* names narrows the window to
the time between a push and its merge, but does not close it.

## What it reads

- Every file under `adr/`: its name, which must be `ADR-NNN-<slug>.md`, and its
  first line, which must be `# ADR-NNN — <title>` with the same number. The row
  each calls for is the one `/new-adr` step 4 spells.
- The appendix's rows, the lines under its `| | |` and `|---|---|` header up to
  the first line that does not open with `|`.
- `git check-attr merge` on the appendix, so a deleted or misspelt attribute
  line fails here rather than at the next pair of ADRs.
- With `--base <ref>`, the ADR file names on that ref, so a number another file
  already holds there is refused before the branch is rebased onto it. A file
  the branch renamed is not another file: the merge base holds it and the
  branch's tree does not.

An empty `adr/` and an appendix with no table fail, so a gate that read nothing
never reports a clean index.

## What it does not claim

- GitHub's own merge was not measured honouring the attribute. Where it does
  not, the pull request still reads `CONFLICTING`, and the rebase that
  answers it (`/ship` step 6) is a local git, which does, so it replays with
  no conflict to resolve.
- It reads the index's rows, not the appendix's prose, and no link outside
  the table; `/check-links` owns those.

## How it runs

Its suite, then the gate, in the fast job of the target's CI workflow, on the
pull request's merge commit, which holds `main`'s ADRs beside the branch's.
Locally, where the branch may be behind `main`, `--base origin/main` after a
fetch reads `main`'s ADR file names, so it refuses the number collision that
merge commit would show, though not a row `main` alone would get wrong:

```bash
py -3.12 -m unittest discover -s .github/adr-index-gate
py -3.12 .github/adr-index-gate/adr_index_gate.py --base origin/main
py -3.12 .github/adr-index-gate/adr_index_gate.py --write
```
