# ADR-461 — The cluster run goes with any service it cannot do without (#3032), amending ADR-447

**Decision.** `tools/remove-service` takes `tools/cluster/` and its workflow whole with the first of Catalog, Inventory,
Notifications, Ordering, Payments, Receipts and Shipping. What is wired to the run goes with it: its three pins in
`.github/pin-age/` and its case in the suite of `tools/rename-product`, in marked blocks, its entries in the secret
scan, its name among the workflows `main-red.yml` watches, and its place in the loop of suites `ci.yml` runs on a
renamed clone. Exchange and Privacy leave the run standing, and a release of a removed service loses its block of
`releases.json` by its name. The last two checks that refused a platform with no service, the declared-reference gate
and CI's `removal-cases`, pass a `src/Services/` that holds `.gitkeep` and nothing else, as the gates of
[ADR-447](ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md) do.
**Why.** `cluster.py` installs Payments and rolls it. `releases.py` walks an order, which five services pass, starts the
mail sink Notifications' Compose unit defines and the fiscal simulator Receipts' does, and asks Compose's model for each
by name. Exchange's release is installed like any other and nothing asks it anything, and all the run says of Privacy is
what its chart needs stated. Cutting the run service by service, as the charts are cut, was rejected: a gate here has to
pass on what a removal leaves, and nothing in `removal-build` starts a cluster, so a run cut down to fewer releases
would be a run nobody had seen pass. Keeping it with a made-up service was rejected as an engine with no subject, as
[ADR-460](ADR-460-a-run-that-places-an-order-goes-with-the-services-an-order-needs-3032-amending-adr-448.md) rejected an
idle harness.
**Consequences.** An adopter who removes one of the seven has no run that installs the charts on a cluster. The charts
are still rendered and judged by `deploy/helm/smoke.sh`, and the rollout's decisions by the canary's suite, but the
steps of `deploy.yml` are tried by nothing until the adopter writes such a run, with this repository's history as the
example. The chapters, and the READMEs of the charts, the canary and the realm, go on describing the run, as
[ADR-102](ADR-102-remove-service-lists-what-still-names-a-removed-service-and-edits-no-document.md) leaves them.
`removal-build` plants a pin in a file that is gone, and the pin-age suite has to refuse it. Where the run stands, its
own suite has to refuse values for a release that is gone, and no cluster is started to try what is left of it. No file
is left that names a sample service and is owed a cut: `owed.txt` holds its heading and no line.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
