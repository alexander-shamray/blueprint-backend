# ADR-382 — Common.Infrastructure.Messaging is a building block of its own (#2782), amending ADR-263

**Decision.** The outbox, the inbox, the consumers, the retention purge, the
process gauges and the operator's switches leave `Common.Infrastructure` for
`Common.Infrastructure.Messaging`, which references `Common.Infrastructure` and
is never referenced by it. The new block holds the `MassTransit` and
`MassTransit.RabbitMQ` references, and `Common.Infrastructure` references no
broker package. Where
[ADR-263](ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)
counts five packages in the set, read six:
`Blueprint.Common.Infrastructure.Messaging` joins it, by directory as every
block does. Every type keeps its namespace, so no `using` changes. A project
that uses a moved type references the new block beside any it already has, and
a consumer in another repository adds the package reference when it moves its
pin.
**Why.** A service that wants the migration runner, the Redis connections or
the idempotency store restored a message broker client with them. No type that
stays uses one that moves, so the line between the two was already there and
only the project did not draw it. The other direction is real: the outbox
carries the trace columns, its table and the inbox's check their schema with
`SqlSchema`, and the purge deletes the idempotency markers, so the reference
points one way.
**Consequences.** A consumer that moves its pin without the new reference fails
to compile on the first moved type, which is the break ADR-263 lets the set
make. ADR-263 asks the breaking change itself to raise the version's prefix;
here the raise follows in a change of its own, because the change contract
keeps the one class that spans the projects, the solution file and
`Directory.Build.props` for a service's own work, so a set published between
the two carries the break under the old prefix. A type's namespace no longer
names its assembly: `Common.Infrastructure.Outbox` is in
`Common.Infrastructure.Messaging`, and a reader finds the project by searching
for the type. `SqlSchema`, the one check on an interpolated schema, stays
internal to `Common.Infrastructure` and is opened to the new block by name, so
the two packages work only at one version, as ADR-263 already asks of the set.
Both blocks are tested by one suite, `Common.Infrastructure.Tests`, whose
fixtures serve both. Each image that copies one project file now copies the
other. **Revisit trigger:** a consumer that wants the operator's switches or
the process gauges and no broker.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
