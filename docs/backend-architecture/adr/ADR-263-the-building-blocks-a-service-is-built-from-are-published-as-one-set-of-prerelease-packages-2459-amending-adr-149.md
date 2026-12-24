# ADR-263 — The building blocks a service is built from are published as one set of prerelease packages (#2459), amending ADR-149

**Decision.** Every project under `src/BuildingBlocks/` but the AI assistant's
two is published to GitHub Packages, so a service in another repository is
built on these blocks rather than on a copy of them. They are one set under one
version, and `Directory.Build.props` owns its membership, by directory, its
identifiers and its version's prefix. An identifier is `Blueprint.` and the
project's name; the assembly and its namespaces keep theirs. The version is a
prerelease, the prefix and `main.<run>`, where the run is the CI run's number.
CI's `packages` job packs the set on every run a stage reads, and a push to
`main` that changed a block of the set, `Directory.Build.props`,
`Directory.Packages.props` or `global.json` has `publish-packages` push all of
it, skipping a version the feed holds. No change has to raise a version to be
published. Where
[ADR-149](ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md)
says the assistant's two packages are the only projects this repository
publishes, read: and this set. Their identifiers, their `Version`s and the rule
that a change raises one are unchanged, and so is every `ProjectReference`
here.
**What is promised.** Each package of the set is one a service references
itself ([§4.2](../04-solution-structure.md)), so none is there only because
another needs it. `Common.Contracts` promises on the wire what
[§9.2](../09-messaging.md) promises between services here, whoever consumes it,
so a service that restores the package counts as a consumer where §9.2 lets a
contract with none be changed in place. The C# surface of all five promises
nothing from one version to the next: a consumer pins one version of the set
exactly and reads the change when it moves. The prefix's minor is raised by a
pull request that breaks that surface on purpose, as a notice to a reader and
not as a gate.
**How a consumer restores it.** Its `nuget.config` names
`https://nuget.pkg.github.com/alexander-shamray/index.json` beside nuget.org and
maps `Blueprint.Common.*` to it under `packageSourceMapping`. The credential is
read from an environment variable and never committed. In GitHub Actions it is
the job's own `GITHUB_TOKEN` under `packages: read`, which reads a public
package from any repository, a private one included, and a private package only
once the package's own settings grant that repository access. On a developer's
machine it is a classic personal access token holding `read:packages` and
nothing else. `blueprint-admin` already restores ADR-149's two this way.
**Why.** A service elsewhere can restore only what is published, and a copy of
the outbox or the dispatcher is a second owner of it. One version, because the
blocks are built and tested together and reference one another: five versions
would let a consumer assemble a set no run here ever tested. A computed
version, because 39 commits changed these blocks in the month before this
record, and a raise by hand, as ADR-150 checks for the assistant's two, would
have two open pull requests meet on one line each time. A prerelease on each
landing, because a change that crosses the repositories would otherwise cost a
release here before its first use there; and a stable version cannot be packed
at all today, since
`Common.Infrastructure` and `Common.Web` depend on OpenTelemetry
instrumentation that is itself prerelease, which NuGet reports as NU5104 and
ADR-019 makes an error. A prefix on the identifiers, because `Common.Domain`,
`Common.Infrastructure` and `Common.Contracts` are other people's packages on
nuget.org, and a consumer reading both feeds could restore one of those. The
assistant's two keep theirs, since a consumer already pins them.
**Consequences.** The set is published whole, so a change to one block ships
five packages, and a pin that only a test project reads ships five that differ
in nothing but their version. Nothing here deletes old ones. A push skips a
version the feed holds, which ADR-149 refuses to do, and is safe here because a
version belongs to one run of one commit; what it buys is that a rerun finishes
a set pushed in part, which is why the set is pushed before the assistant's two:
a rerun's push of those is refused, and a refusal skips what follows. A run's
number starts again if `ci.yml` is renamed, and
its versions would then sort below those published, so a rename raises the
prefix. No check compares the C# surface with the last version's: a break is
found by the consumer's compiler. A pull request packs the set but publishes
nothing, so the push itself is first proved on `main`. A package's visibility is
a setting on GitHub that no file here holds. And a building block is now read by
code this repository cannot search: a type with no caller here may have one
elsewhere. **Revisit trigger:** a consumer that needs a compatibility promise,
which is when the surface is gated against a baseline and stable versions are
cut.

**Amended by
[ADR-279](ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)**:
the alert rules and dashboards are published as an image under the set's
version, and a change to them publishes the set too.

**Amended by
[ADR-382](ADR-382-common-infrastructure-messaging-is-a-building-block-of-its-own-2782-amending-adr-263.md)**:
the set gains `Blueprint.Common.Infrastructure.Messaging`, split out of
`Blueprint.Common.Infrastructure`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
