# ADR-238 — The scaffold's edits to the composite host are anchored a file at a time, and no record counts them, amending ADR-232

**Decision.** What anchors each edit the scaffold makes to the composite
host's files is `tools/new-service/scaffold/composite.py`'s to say, a file
at a time: the template's own line where the file has one a render can
rename, and the file's closing lines for the defaults file, where a host is
a subtree and no line of the template's is the place a new one goes. An
edit still refuses, naming the file, where its anchor is not there once. No
record says how many anchors there are.
**Why.** [ADR-232](ADR-232-the-scaffold-joins-a-rendered-service-to-the-composite-host-and-its-removal-takes-it-out-adding-to-adr-226.md)
says each edit is anchored on the template's own line and that the scaffold
holds five more anchors. Neither is so: the defaults file is anchored on its
tail, and the anchors are more than five, several to a file. A count in a
record is a restated value with no owner to follow, and the script that
holds the anchors is the one place that cannot be wrong about them.
**Consequences.** A reader who wants the anchors reads the script, and
`composite.py`'s own opening lines are corrected with this record, since
they said the same of every anchor. The defaults file's shape, its last
host's subtree closing `Hosts` at the end of the file, is one more thing a
hand edit can move, and a render refuses until the scaffold follows.
ADR-232's decision is otherwise as it was.

**Amended by
[ADR-240](ADR-240-no-record-says-what-kinds-of-line-anchor-the-scaffolds-edits-to-the-composite-host-amending-adr-238.md)**:
the anchors are of more kinds than the two this record names, and no record
names them. This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
