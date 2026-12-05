# ADR-240 — No record says what kinds of line anchor the scaffold's edits to the composite host, amending ADR-238

**Decision.** What places each edit the scaffold makes to the composite
host's files is `tools/new-service/scaffold/composite.py`'s to say, and no
record says it again: not how many anchors there are, and not what kinds of
line they are. The script's opening lines say the one thing true of all of
them, that each is a line of the file edited that must be there once, and
its constants and functions are the list.
**Why.** [ADR-238](ADR-238-the-scaffolds-edits-to-the-composite-host-are-anchored-a-file-at-a-time-and-no-record-counts-them-amending-adr-232.md)
gave the anchors to the script and then described them: the template's own
line, or the defaults file's closing lines. The script also places a row
beside the gateway's in the table, a port on the Dockerfile's one line of
them, and the Compose file's lines by the keys of the service they sit
under. ADR-232 counted the anchors and was wrong, ADR-238 sorted them into
kinds and was wrong, and the lesson of both is the same: a description of
another file's lines is a restatement, and it drifts.
**Consequences.** A reader who wants to know what a hand edit to the
composite host's files can break reads the script. Three records now stand
behind one docstring, which is the cost of having described it twice.
ADR-238's decision that the anchors are the script's is otherwise as it
was.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
