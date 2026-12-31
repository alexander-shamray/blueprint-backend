# ADR-451 — The library chart keeps a service's part in a file of its own (#3032), amending ADR-447

**Decision.** What one service alone asks of `deploy/helm/common` stands in a file of its own, `templates/_<chart>.tpl`:
its settings, its secrets, its egress, the volumes it mounts and what the chart refuses about them. The file's first
line names the service it is removed with, as a shared suite's does. `_parts.tpl` holds the lists that call them, one
for each place the shared templates ask, with a chart a line. The shared templates ask a list and never a service, and
the two refusals that named the charts allowed a setting read those names from a list too. The kinds of `jurisdiction`
that ADR-053 and ADR-120 name stay shared, though Notifications alone states a language set today, since any service
that writes to people has them. [`tools/remove-service`](../../../tools/remove-service/README.md) deletes the file and
takes the service's charts out of the lists. `smoke.sh` refuses a part's template on no list and a line with no template
behind it. What a service's chart asks of a deployment moved from `deploy/helm/README.md` to a `README.md` beside that
chart, which goes with it. This is the library chart's part of the empty platform that
[ADR-447](ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md) listed under the
charts.
**Why.** The library held the payment channels, the fiscal channels, the price rules and the push providers of a shop
between the settings every host has, so an empty platform kept about eight hundred lines nobody there can use, and an
adopter who removed one service could not tell which of them were still read. Marks round each block, for the tool to
cut between, were rejected: there were some forty of them in three files, and a block added without its marks would
have stayed behind unseen. A list by hand is needed because a Helm template cannot ask which other templates exist, and
an `include` of a missing one fails the render. Moving each part into the service's own chart was rejected, because
Payments has two charts that read the same channels, and one copy each would drift.
**Consequences.** A capability is now read in two places, the shared template that asks and the part that answers, and a
new kind of question needs a new list. A part's ConfigMap keys, variables and egress rules now come after the shared
ones, which changes nothing a host reads but moves the values checksum where a key changed place. Over the shipped
values that is Receipts and Shipping, whose pods the first upgrade after this rolls once. Without its part, a removed
service's setting stated on another chart is no longer refused: it is a value nothing reads, and no secret is mounted
for it. A table under `jurisdiction` still is, because the shared half takes a member it does not know for a window.
`identity.clientCredentials` and `objectStore.enabled` stay refused on a chart the lists do not name, so whoever adds a
service that presents a grant or reaches the store adds its chart there.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
