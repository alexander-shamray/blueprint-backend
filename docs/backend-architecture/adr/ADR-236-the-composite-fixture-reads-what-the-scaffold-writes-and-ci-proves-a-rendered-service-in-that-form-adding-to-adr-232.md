# ADR-236 — The composite host's fixture reads what the scaffold writes, and CI proves a rendered service in that form, adding to ADR-232

**Decision.** `CompositeWorld`, the fixture that starts every row of
`HostTable` in one process, names no host's connections and no database's
migrator. It takes each host's
connections from the composite form's Compose file, the lines
[ADR-232](ADR-232-the-scaffold-joins-a-rendered-service-to-the-composite-host-and-its-removal-takes-it-out-adding-to-adr-226.md)'s
render already writes and `HostTableTests` already holds each row to, points
each at its own containers, and runs one migrator a distinct database, found
in that database's test-support project by the name every such project gives
it. The test project references those projects by pattern, so a rendered
service's arrives with its directory. A guard that starts no container
fails where a row's database has no migrator the fixture can find. CI's
scaffold build compiles the composite host's test project on the rendered
tree, runs that guard and `HostTableTests` there, and starts every host,
the rendered ones among them. The scaffold writes nothing it did not write
before.
**Why.** ADR-232 left two things to a hand: an entry in the fixture, without
which the suite failed for a rendered host, and any proof of the join on a
rendered tree, which only the scaffold's own suite gave. A second form that
is checked only for the services someone remembered is the drift
[ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)'s
table test exists to stop, one step further out. Deriving the fixture was
chosen over a sixth scaffold edit because the fixture had no template line
to anchor on and the files it now reads are ones the render is already held
to.
**Consequences.** The migrator is found by a naming convention, so a
service whose test-support project is shaped otherwise is refused by the
guard and not by the compiler. The BFF, whose test-support project carries
no migrator, keeps the one entry written by hand, and a key a host needs
beyond its connections is still written in the fixture, as the reference
hosts' are. The fixture parses a Compose file's lines, and refuses one that
names a connection in a form it does not read, since that host would start
with none. The scaffold build is
longer by a build of the composite host's tests and the start of every
host, containers included, which is most of what it now costs; the start
is its own step and is the part to cut if the job's time is wanted back.
The order walk is still run on the tree as it stands and not on a rendered
one.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
