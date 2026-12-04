# ADR-229 — A re-pushed .NET runtime tag is one pull request per image across every Dockerfile, amending ADR-221

**Decision.** The docker entry in `.github/dependabot.yml` puts the `aspnet`
and `runtime` images in one group, `dotnet-images`, grouped by dependency
name, so a digest that moves under a pinned tag is one pull request for each
of the two images, editing every Dockerfile that names it, rather than one
for each directory. Every other image the entry moves keeps a pull request
per directory.
**Why.** [ADR-221](ADR-221-every-images-base-is-pinned-to-its-index-digest-beside-its-tag-2166-item-7.md)
pins every service's base to its digest, so one re-push of
`10.0-noble-chiseled-extra` opened a pull request per directory, each a
one-line change to one of the same two digests (#2270 to #2287), each running
the full CI matrix and each reviewed and merged on its own, while the services
not yet merged shipped the old base. The bytes each line names are the same,
so the review is one decision, and a split one lets the services run
different bases for as long as the stragglers wait.
**Consequences.** A grouped pull request builds every image whose base it
moves, so one service whose build the new base breaks holds the move back
for all of them, where a pull request per directory let the others land.
Cross-directory grouping applies to version updates only, so a security
update still opens per directory.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
