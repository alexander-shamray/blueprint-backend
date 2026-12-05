# ADR-232 — The scaffold joins a rendered service to the composite host, and its removal takes it out, adding to ADR-226

**Decision.** `tools/new-service` writes a rendered host into every file
[ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)'s
composite host names its hosts in — the project's references, `HostTable`,
the defaults file, the composite Compose file and the composite Dockerfile —
in each of the three shapes
[§4.5](../04-solution-structure.md#45-adding-a-service) renders, and
`tools/remove-service` takes the same lines out and leaves each file as it
was. Each edit is anchored on the template's own line in that file and
refuses, naming the file, when the anchor is not there once. With no
composite project in the tree the step writes nothing. ADR-226's sentence
that the scaffold does not add a new service's row no longer holds;
`HostTableTests` stays the check that a host the solution has is a host the
composite host runs, for a host added by hand.
**Why.** ADR-226 left the composite form to its test: a rendered service
built, passed its own suites and was missing from the second form until
somebody read a failure and edited five files by hand, and a removed one
left a project reference that failed the build. A form that every new
service has to be added to by hand is the form that falls behind, which is
the failure ADR-226's own last consequence names. The scaffold already
writes a service into every other shared file, so the composite host's were
the exception rather than a different kind of file.
**Consequences.** The scaffold now holds five more anchors, each a line
that a hand edit to the composite host can move, and a moved anchor stops
every render until the scaffold follows. A worker's health port in the
composite form is allotted by the scaffold, not chosen by the caller. The
fixture that boots every row for the order walk, `CompositeWorld`, is still
written by hand, so that suite fails for a rendered host until it has an
entry there; the scaffold's README says so. CI's scaffold build does not
compile the composite host for a rendered service, so the join is held by
the scaffold's own suite and by `HostTableTests` on the tree as it stands,
not by a build of the rendered tree. Removing a reference service leaves
the gateway's and the BFF's own mentions of it in the composite defaults
for a hand to clear, as it does elsewhere.

**Amended by
[ADR-236](ADR-236-the-composite-fixture-reads-what-the-scaffold-writes-and-ci-proves-a-rendered-service-in-that-form-adding-to-adr-232.md)**:
`CompositeWorld` reads a host's connections and finds its database's
migrator, with no entry written for a rendered host, and CI's scaffold
build compiles and starts the composite host on a rendered tree. This record is
otherwise unchanged.

**Amended by
[ADR-238](ADR-238-the-scaffolds-edits-to-the-composite-host-are-anchored-a-file-at-a-time-and-no-record-counts-them-amending-adr-232.md)**:
an edit's anchor is the script's to say, the defaults file's is its closing
lines, and the anchors are not five. This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
