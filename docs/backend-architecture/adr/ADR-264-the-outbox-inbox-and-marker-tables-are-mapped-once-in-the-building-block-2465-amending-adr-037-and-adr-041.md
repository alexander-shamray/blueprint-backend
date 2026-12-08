# ADR-264 — The outbox, inbox and marker tables are mapped once, in the building block (#2465), amending ADR-037 and ADR-041

**Decision.** `OutboxMessageConfiguration`, `InboxMessageConfiguration` and
`IdempotencyMarkerConfiguration` are in `Common.Infrastructure`, each beside
the entity it maps, and no host has a copy. Each takes the schema as its one
argument. A context applies by name the ones whose tables it has, after the
scan of its own assembly
([§7.2](../07-persistence.md)): a publishing service all three, a pure
consumer the inbox and the markers, the BFF the inbox. `Common.Infrastructure`
references EF Core's SQL Server provider, for the claim index's included
columns. Migrations stay in each service, and so do the tests that read the
applied schema back.
**Why.** [ADR-037](ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md)
and [ADR-041](ADR-041-the-markers-delete-identifies-a-row-by-a-rowversion-not-a-timestamp.md)
had each service map the marker table itself, as each already mapped the
other two. The copies' code differed in the schema alone. The entity,
the SQL that claims and purges the rows, and the widths and names both use
were already the building block's, so a copy was a place to be wrong about a
shape another project decides, and a change to one column was an edit in
every host. The schema is an argument and not the context's default, so the
types have no parameterless constructor and a scan of
`Common.Infrastructure` would apply none of them: a pure consumer cannot gain
an outbox by scanning one assembly too many. The included columns could be an
annotation by name instead of a call, which needs no reference; every host
that uses the block carries the provider already, so the string would save
nothing and no compiler would read it.
**Consequences.** A change to one of the three configurations changes every
host's model at once, and each service owes a migration in the same pull
request. One that is missing stops that service's migrator, which EF Core
refuses to run on a model its snapshot does not match. A service in another
repository meets the same refusal when it takes a newer package
([ADR-263](ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)),
and adds the migration then. The package now brings the SQL Server provider
with it; its statements were written for SQL Server before. A new context that
forgets the inbox's or the markers' configuration does not build its model,
since neither entity has a key by convention. One that forgets the outbox's
does: the entity is mapped by convention through its `DbSet`, and the first
migration generated from it shows the wrong shape.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
