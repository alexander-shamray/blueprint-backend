# ADR-446 — Removing Catalog leaves the scaffold its template (#3032), amending ADR-439 and ADR-443

**Decision.** `tools/remove-service` removes Catalog as it removes any other service. As it does, it moves what the
scaffold renders from to `tools/new-service/template/`: the files a render copies, Catalog's Compose unit, and Catalog's
own entries in the three shared files a render copies an entry from. The scaffold reads Catalog while
`src/Services/Catalog` is there, and that directory once it is not. Each copied file ends in `.tmpl` there, and the
entries are in one `shared.json`. The files a render creates are byte for byte the same from either, in all three
shapes, and it edits the same shared files; `tools/remove-service`'s suite holds that. The scaffold also no
longer needs another service, or another worker, to place its edits beside. This repository commits no such directory.
CI's `removal-build` removes Catalog alone as it does each other service, and its last case removes every service in one
tree.
**Why.** [ADR-062](ADR-062-the-domain-is-a-reference-implementation.md) tells an adopter to replace the domain, and the
tool refused the one service every clone has to lose in the end, because removing it left nothing to render from. A
template directory beside Catalog was rejected for the reason [§4.5](../04-solution-structure.md) gives: it is a second
copy that nothing builds and nothing reconciles. Moving the files at the removal keeps one copy at any time. Reading the
template out of the git history was rejected, since a fork may start from an archive with none. Making the first service
an adopter writes the template was rejected too: its domain would have to be classified line by line, as Catalog's is.
**Consequences.** Once Catalog is gone nothing builds the template by itself, and nothing changes it when a building
block does. An adopter who changes a building block's surface edits the kept files too, and learns of it when they build
the next service they render. The suffix hides the kept files from the build, a restore and an editor's C# tooling. The
secret scan does read them, and their entries are written at the removal with the reasons the same literals already had.
`Catalog` stays a name the scaffold refuses, since it is what a render replaces. The tests of an order in the composite
suite go with Catalog, since no order can be placed for a product nobody published. Both tools' own suites read Catalog,
so they do not run in a fork without it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
