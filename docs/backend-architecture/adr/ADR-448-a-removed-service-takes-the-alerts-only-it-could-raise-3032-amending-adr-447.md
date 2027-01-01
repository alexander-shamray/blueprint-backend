# ADR-448 — A removed service takes the alerts only it could raise (#3032), amending ADR-447

**Decision.** `tools/remove-service` cuts an alert or a dashboard panel when the removal takes the last source of a
metric it reads. The observability gate's own scan says which metrics those are, read with the service and without it.
An alert in `awaiting-signal.yaml` has no source to compare, so it goes when the service's name opens its metric's. With
an alert go its promtool cases, its runbook, where no other alert names that one, and the runbook's game-day script or
its reason for having none. An alert that serves every service stays, and so does its runbook, which may go on naming a
sample service as its example. A link to a deleted runbook from one that stays becomes plain text. The tool still edits
no chapter: `deploy/observability/removed-runbooks.txt` lists the runbooks it deleted, and the gate, which holds
[§13.9](../13-observability.md)'s table to the directory, excuses those alone. A line for a runbook that is on disk, or
that the chapter names no longer, is refused. The gate's check 8 passes a `src/Services/` that holds `.gitkeep` alone,
as the two gates ADR-447 names do. The SLO and stress runs leave
[ADR-447](ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)'s part for the alerts
and become a part of their own, judged by their own suites, and so do the game days' suites and harness, but for
`coverage`, which this part keeps green.
**Why.** Many of these alerts do not carry their service's name: `BusinessVolumeDrop` reads `orders_placed_total`. A
list of alerts by service would be a second copy of what the code already says, and a new alert would be missing from
it. The metric is the fact the gate judges, so a cut made by it leaves what the gate accepts. Letting the chapter name
any missing runbook on an empty platform was rejected, because removing one service leaves the same gap and no marker,
and because a mistyped name would then pass. Editing the chapter was rejected because
[ADR-102](ADR-102-remove-service-lists-what-still-names-a-removed-service-and-edits-no-document.md) decided that the
tool opens none, and [ADR-105](ADR-105-appendix-e-has-no-per-service-unit-so-remove-service-still-edits-no-document.md)
kept that. The load runs were split off because they place orders in the shop, so they need a new subject and not a cut.
**Consequences.** Until an adopter edits the chapter it describes runbooks that are gone, and the list is the only thing
that says so. Links from other documents to a deleted runbook are dead, since the tool rewrites only those in the
runbooks that stay. A comment or a runbook that stays may cite an alert that went. An awaiting alert whose metric does
not open with its service's name would stay, with nothing to say it should not. The tool reads shapes the gate does not
enforce, a panel at four spaces, and a rule whose `- alert: <name>` line holds nothing more, in a group at two. A
dashboard written another way is refused. A rule the tool missed is caught by `gates_after.py`, which runs the gate
after every removal; a group it left empty is not. A deployment that loads the published rules gets the shorter file,
and its Grafana closes the gaps the cut panels leave.

**Amended by [ADR-450](ADR-450-a-load-run-is-an-engine-and-a-journey-and-a-removal-takes-the-journey-3032-amending-adr-448.md)**:
the part for the SLO and stress runs has landed. A removal takes a run's journey, and the engine that stays refuses to
start without one.

**Amended by [ADR-460](ADR-460-a-run-that-places-an-order-goes-with-the-services-an-order-needs-3032-amending-adr-448.md)**:
the game days go whole with Catalog or Ordering, suites and harness included.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
