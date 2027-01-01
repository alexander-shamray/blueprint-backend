# ADR-452 — The messaging gate excuses the row of a removed service (#3032), amending ADR-447

**Decision.** [`tools/remove-service`](../../../tools/remove-service/README.md) writes the name of each service it
takes out, where the appendix's table of messages has a row for it, to `.github/messaging-gate/removed.txt`. The gate
lets such a row stand with no host behind it, and refuses a line whose host is there or whose row has gone. Every other
comparison goes on as it did: a host that is left still has to do what its row says. This is the messaging gate's part
of the empty platform that
[ADR-447](ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md) listed.
**Why.** The tool edits no appendix, because what the reference domain says is the adopter's to rewrite, so the gate
failed on the row of every removed service until that rewrite was done, and the pipeline with it. Having the tool cut
the rows was rejected: the same table says which service owns an event, and the prose around it argues from rows that
would be gone. Letting any row stand without a host was rejected, since a host renamed by mistake would then pass.
**Consequences.** While the row stands, no gate reports a consumer left without its publisher. Once the adopter deletes
the row, the gate refuses the line, and §3.2's closure names what else is owed: each event a row that is left still
consumes from it or published to it alone, and the service's lines in `outside.txt`.
**Amended by [ADR-456](ADR-456-the-bffs-order-projection-goes-with-ordering-3032-amending-adr-452-and-adr-454.md)**:
`removed.txt` also names an event that a host which stays consumed by a part that went.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
