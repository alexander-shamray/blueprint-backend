# ADR-447 — The empty platform loses one shared artefact at a time, each with the gate that judges it (#3032), amending ADR-102

**Decision.** `tools/remove-service` takes a removed service out of the artefacts the services share, and not only out
of the files the scaffold edits. It learns them one part at a time. A part cuts one artefact, turns green on the empty
platform the gate that judges it, and shows that gate refuse a mistake planted there.
`tools/remove-service/gates_after.py` holds each pair of gate and mistake, and CI's `removal-build` runs it after every
removal. The first part is the service's entries in `ci.yml`, judged by the pipeline gate's `filters`, `images` and
`shards`, and in `dependabot.yml`, which only the tool's own suite judges. The parts that follow, with what judges each:
the alerts, dashboards, runbooks and game days, by the observability gate; the charts, canary files and the cluster run,
by the canary's check and the Helm smoke; the gateway's routes and what its Compose unit waits for, by its tests and
Compose's reading of the model; the realm, by the realm gate; the object store's accounts, by its check; the contracts,
the saga's messages and the suites that log in with a service's broker or Redis account, by the messaging and broker
permission gates and those suites; the BFF, by its build and its tests; the simulators with the protocols they speak, by
the build; and the suites of the gates and tools that read a sample service in the real tree, this tool's and the
scaffold's among them, by themselves. One rule says which file may go on naming a sample service: one where the name
wires nothing. The tool's README states it, `on-purpose.txt` lists those files, the harness's own aside, which its
manifest lists, and `owed.txt` lists each file a later part has to cut. The tool's suite removes every service from a
copy of the repository and fails on a file neither list covers and on a line no file needs. A run now prints only the
files a reader still has to decide on, and counts those that name a service on purpose, so the chapters and Appendix E
are no longer in the list, as [ADR-096](ADR-096-a-chapter-names-a-reference-service-only-as-evidence.md) and
[ADR-105](ADR-105-appendix-e-has-no-per-service-unit-so-remove-service-still-edits-no-document.md) had them. The tool
still edits no document, except that a runbook, a protocol, `docs/personal-data.md` and the README beside an artefact go
with their artefact. A `src/Services/` that holds `.gitkeep` and nothing else was emptied on purpose: the pipeline
gate's `filters` and the domain-name gate, which refuse to read no service, pass on it, and `gates_after.py` runs both.
**Why.** [ADR-102](ADR-102-remove-service-lists-what-still-names-a-removed-service-and-edits-no-document.md) left
everything outside the scaffold's splices to a list for the adopter to read. With all nine services gone that list is
about a thousand files, most of which name a service only in a record or a made-up tree, so it hides the few hundred
that are wired to something no longer there. The gates that would say so were red on the empty platform for the same
reason, and nobody could tell a leftover from a defect. One large cut was rejected: the parts share no code, and each
has a gate that can judge it alone. A list of what is left to cut, without the list of what stays, was rejected too,
since a file added tomorrow would be on neither and nothing would say so. Dropping the guard against an empty read was
rejected, because a reader that lost its directory looks the same as a platform with no service, and the marker tells
them apart.
**Consequences.** Until the last part lands the empty platform still has red gates, and `owed.txt` says which files they
are red over. Two more refuse a platform with no service until one is rendered, the declared-reference gate and CI's
`removal-cases`, and no part settles them yet. Some suites read a service's file without naming the service, which
`owed.txt` cannot show: the ones of the comment, SQL style and declared-reference gates. A new file that names a sample
service in a place no line covers fails the tool's suite, on a pull request that has nothing to do with removing one. A
line for a directory covers the files in it that would have deserved a look, which is the price of not listing a
thousand of them. The messaging gate compares the code with a table in Appendix E, which the adopter replaces and the
tool does not edit, so the part that cuts the contracts has to settle what that gate asks of a platform with no service.
[ADR-443](ADR-443-remove-service-keeps-a-proto-a-caller-compiles-3032-amending-adr-439.md) keeps the BFF and a removed
service's contracts for whoever takes its place, and stands until the parts that cut them land. Each of the two has to
say whether it cuts for one removed service or only for all of them, and to amend that record.

**Amended by [ADR-448](ADR-448-a-removed-service-takes-the-alerts-only-it-could-raise-3032-amending-adr-447.md)**:
the part for the alerts, dashboards, runbooks and game days has landed. The SLO and stress runs, and the game days'
suites and harness, are two parts of their own. A runbook whose alert serves every service stays, names a sample service
as its example, and loses its links to a deleted one. The observability gate passes the emptied `src/Services/` too.

**Amended by [ADR-451](ADR-451-the-library-chart-keeps-a-services-part-in-a-file-of-its-own-3032-amending-adr-447.md)**: the library chart's part of a service
is a file of its own, and what a chart asks of a deployment stands beside that chart.

**Amended by [ADR-452](ADR-452-the-messaging-gate-excuses-the-row-of-a-removed-service-3032-amending-adr-447.md)**:
the messaging gate excuses a removed service's row, which the tool lists for it, so that question no longer waits for
the part that cuts the contracts.

**Amended by [ADR-458](ADR-458-the-object-store-goes-with-the-upload-it-is-for-3032-amending-adr-447.md)**: the object store goes
whole with Catalog's upload, so no account of it is left to cut.

**Amended by [ADR-461](ADR-461-the-cluster-run-goes-with-any-service-it-cannot-do-without-3032-amending-adr-447.md)**:
the cluster run goes whole, and is no longer a part with the charts and the canary files. It was the last part, so
`owed.txt` lists nothing. The declared-reference gate and `removal-cases` pass the emptied `src/Services/` too.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
