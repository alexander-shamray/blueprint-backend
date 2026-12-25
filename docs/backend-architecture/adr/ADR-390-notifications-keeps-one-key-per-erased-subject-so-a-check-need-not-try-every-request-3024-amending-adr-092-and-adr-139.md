# ADR-390 — Notifications keeps one key per erased subject, so a check need not try every request (#3024), amending ADR-092 and ADR-139

**Decision.** This record amends
[ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)
and
[ADR-139](ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md).
**When Notifications erases a subject it keeps one row in
`notifications.ErasedSubjectKeys`, `ErasedSubjectKeyRow.KeyOf` of the
subject**, written in the erasure's transaction, once however many requests
name them. The row holds no request and no time. The audit row is stamped
`SubjectKeyed` with it, a column of Notifications' own beside the shared
mapping, which stands
([ADR-267](ADR-267-the-erasure-audit-table-is-mapped-once-in-the-building-block-2477-amending-adr-264.md)).
An `IErasedSubjects` check tries the hashes of the unstamped rows its bound
admits, then looks the key up. No key and no match is not erased. With a key, a
check that counts every request is answered by it, and one bounded by an
instant or by the requests an order was placed under tries the rows its bound
admits, as before.
**Why.** The contact read's check has no instant to be bounded by, so ADR-139
left it asking every row, and its cost grew with every request ever closed,
whoever had raised it. A window on that read was refused: the identity account
outlives the erasure, so the read can return the mailbox of a subject whose
request closed long ago, and the check that takes it out of the contact table
again would no longer find them. ADR-139 held that ADR-092's salt rules a key
out. It rules out one on the audit row, where two requests for one person would
carry the same value; a key apart from the rows, naming no request, links none.
The key's own salt is fixed and Notifications' alone, so it matches no key
another holder might keep. A cache of the rows still tries every hash.
**Consequences.** **Whoever reads the database can count the people erased, and
not only the requests**, and can test a subject id they already hold with one
lookup where they had to try each row; they learn no id either way. The table
has no window, as the audit rows have none
([ADR-095](ADR-095-a-closed-erasure-request-is-kept-as-the-evidence-and-has-no-retention-window.md)),
and the salt can never change, since no key could be made again. A row written
before the key existed cannot be given one, because its subject is not known, so
a check goes on trying those its bound admits; their number no longer grows, and
a reissue takes its row out. A release before this one leaves its rows unstamped, so a
rollout or a rollback misses nobody. A check about a subject who was erased, for
an order record from before `SourcedAt` that lists a request, still asks every
row. A registration's and a preference's read is not keyed: its instant is now,
so ADR-139's margin bounds it. The other holders keep ADR-139's cost, and each
may take this form in its own schema.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
