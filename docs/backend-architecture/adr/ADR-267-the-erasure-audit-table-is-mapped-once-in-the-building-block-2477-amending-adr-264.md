# ADR-267 — The erasure audit table is mapped once, in the building block (#2477), amending ADR-264

**Decision.** `PersonalDataErasureConfiguration` is in `Common.Infrastructure`
and takes the schema as its one argument, as
[ADR-264](ADR-264-the-outbox-inbox-and-marker-tables-are-mapped-once-in-the-building-block-2465-amending-adr-037-and-adr-041.md)'s
three do. Each holder of personal data
([§11.7](../11-identity-authorization.md)) applies it by name in its context,
and no host has a copy. The entity stays in `Common.Domain`, and migrations
stay in each holder. `ErasureReporter` is not moved: each holder keeps its own.
**Why.** ADR-264 moved the tables whose entities are in `Common.Infrastructure`
and left this one, whose entity is in `Common.Domain`, which may not name EF
Core. Five holders mapped it, and the copies' code differed in the schema
alone. The index the erasure check reads is part of that mapping, so a holder
whose copy fell behind would have kept a correct check on a slow read. The
reporter is different: it holds the name Privacy waits for
([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)),
which is the holder's own, and the test that compares the holders with the
deployed responder set reads that name from each holder's file.
**Consequences.** A change to the mapping changes every holder's model at once,
and each owes a migration in the same pull request, as ADR-264 says of its
three. A new holder that declares the `DbSet` and forgets the configuration
still builds its model, because the entity has a key by convention, and its
first migration shows the wrong table; once it has a reporter, the coverage
test fails. That test finds a holder's table by the line that applies the
configuration, so the line stays in the context's own file.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
