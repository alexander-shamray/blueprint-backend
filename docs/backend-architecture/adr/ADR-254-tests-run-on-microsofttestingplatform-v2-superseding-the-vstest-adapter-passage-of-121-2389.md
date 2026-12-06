# ADR-254 — Tests run on Microsoft.Testing.Platform v2, superseding the VSTest-adapter passage of §12.1 (#2389)

**Decision.** `dotnet test` runs on Microsoft.Testing.Platform, which
`global.json`'s `test.runner` selects, and `xunit.v3` 4 is the framework on
it. No test project references `xunit.runner.visualstudio` or
`Microsoft.NET.Test.Sdk`. `Directory.Build.props` gives every project whose
name ends `Tests` three runner extensions:
`Microsoft.Testing.Extensions.TrxReport` for `--report-trx`,
`Microsoft.Testing.Extensions.HangDump` for `--hangdump` and `coverlet.MTP`
for `--coverlet`. It also sets coverlet's filter to the Domain assemblies and
names each report for its project, replacing `coverage.runsettings`.
Filters keep the VSTest syntax, which `xunit.v3` 4 reads from `--filter`.
A stage run over the whole solution passes `--ignore-exit-code 8`, since
one project holding none of a stage's tests would fail the run; the
no-daemon filter keeps the exit, as every project holds tests it selects. In
`ci.yml` that run must write `--report-trx` into a stage directory that the
stage gate floors, and the pipeline gate's `runs` subcommand refuses any
other shape there; a local command in `docs/testing.md` is not gated. A run
of one project keeps exit 8.
This supersedes the passage of [§12.1](../12-test-strategy.md) that rested
discovery on a VSTest adapter.
**Why.** `xunit.v3` 4 ships only for Microsoft.Testing.Platform v2, and its
MSBuild target refuses VSTest-mode `dotnet test` on the .NET 10 SDK, so every
suite failed under every command this repository runs (#2389).
Staying on 3.x would freeze the framework. The `xunit.v3.mtp-off` variant
would keep VSTest, but it breaks the mutation sweep, whose Stryker runner is
pinned to the testing platform because VSTest reported false clean results.
The move also closes §12.1's trap at its source: on the platform, a missing
extension or an unknown option exits 5 before any test runs, and a filter
that selects nothing exits 8. Before, both went green. Coverlet rather than
`Microsoft.Testing.Extensions.CodeCoverage`, because the latter is under the
Microsoft .NET Library licence, which is not open source. Admitting it would
have added a line to the licence gate's allow-list, a decision about every
future dependency, to keep a figure §12.9 calls a diagnostic.
**Consequences.** The trap is not gone: a stage over the whole solution
ignores exit 8, so an empty stage still exits zero. The stage gate's floors
still catch it, now with `runs` pinning every such run to a directory those
floors read. A new test project that holds only container tests makes the
no-daemon filter `Category!=Integration` fail with exit 8, which is loud
but surprising. Coverage is now a package of its own with a
licence-register row, where it used to arrive with the test SDK. Coverlet
counts lines a little differently from Microsoft's collector: on the unit
stage the per-assembly figures moved by up to two points. Coverlet also
rewrites each Domain assembly on disk for the run, which is one more reason
the architecture gates run first and uninstrumented. Stryker's
testing-platform runner is still a preview. On the Privacy and Ordering
domain suites it reported the same mutants killed on both runners. The old
VSTest options, `--logger`, `--collect`, `--settings` and `--blame-hang`,
are refused by name, so a copied command fails rather than half-running.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
