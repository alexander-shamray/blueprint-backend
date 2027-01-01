# The messaging gate

**The claim: [§3.2](../../docs/backend-architecture/03-bounded-contexts.md)'s
table, which [Appendix
E.1.1](../../docs/backend-architecture/appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)
holds, says what each host publishes, consumes and accepts, and the code does
exactly that.** The appendix is the owner of the facts; this gate is the check,
and it fails naming the row and the name that differ.

| Subcommand | Refuses | Reads |
|---|---|---|
| `check` | a name a row's Publishes, Consumes or Accepts cell holds and its host's code does not, and the reverse; a host under `src/Services/` or `src/BFF/` with no row, and a row with no host; a name in a Consumes cell that is not in exactly one Publishes cell, and a name in a Publishes cell that is in no Consumes cell and no `outside.txt` line, which are §3.2's own two closure comparisons; an `owed.txt` line that is malformed or no longer a difference; and an `outside.txt` or a `removed.txt` line that is malformed or no longer true | §3.2's table, and per host the contract types its `*IntegrationEventMapper.cs` maps a domain event its `Registry` names to, comments left out of every file, the events its endpoints bind with `ConfigureConsumer<IntegrationEventConsumer<T>>`, the `Event<T>` properties of a `MassTransitStateMachine<TState>` its endpoints bind with `ConfigureSaga<TState>`, and the commands it binds with `ConfigureConsumer<CommandConsumer<T, …>>` |
| `report` | nothing | the same code, printed as JSON per host: the table the code implies, for a sibling repository's broker map to compare with |

**Bound, not registered.** An `AddConsumer` line with no `ConfigureConsumer`
binds nothing, and the broker never delivers to it, so only the binding counts
as consuming. A saga is held to the same rule: `AddSagaStateMachine` registers
it, and its events count only where `ConfigureSaga` names its instance type.
A host is a directory under `src/Services/`, and the BFF is the
whole of `src/BFF/`, named by its one project whose name prefixes the others.

**`owed.txt` is the one way a difference passes**, and only in one direction:
a name the table states and the code has not built yet, with the issue that
builds it. Code ahead of the table cannot be owed, because the table is the
contract and its row is what is wrong. A line whose difference has gone fails
until it is deleted, so the list empties itself as the work lands.

**Nothing is committed but the check.** The generated table is printed, never
written to the tree: a committed copy would be a second owner of §3.2's facts,
and the diff against the appendix is what the gate is for.

**`outside.txt` is the one way an event may have a publisher and no consumer
here**: the service that consumes it is an adopter's, and the line names the ADR
that says so. Nothing checks that such a service exists. A line fails once a row
consumes its event or its host stops publishing it.

**`removed.txt` is the one way a row may have no host.** `tools/remove-service` writes a line for each service it
takes out whose row is in the table, since it edits no appendix
([ADR-452](../../docs/backend-architecture/adr/ADR-452-the-messaging-gate-excuses-the-row-of-a-removed-service-3032-amending-adr-447.md)).
Every other comparison goes on: a host that is left still has to do what its row says, and an event that only the
removed service published still has its one row. A line whose host is there, or whose row has gone, fails until it is
deleted. `<host> consumes <event>` is its other line, for an event that a host which stays heard only by a part that
went with the service
([ADR-456](../../docs/backend-architecture/adr/ADR-456-the-bffs-order-projection-goes-with-ordering-3032-amending-adr-452-and-adr-454.md)).
It fails once the host consumes the event again, or the row no longer says it does.

## How it runs

Its suite, then `check`, in the fast job of [`ci.yml`](../workflows/ci.yml).
The suite holds a negative case for each refusal beside its positive control,
cases whose subject is the parser, and two whose subject is coverage of this
repository: every host under `src/` has a row and every row a host, bar one
`removed.txt` excuses, and every host's code yields at least one name, unless
the host reads nothing and every name its row states is in `owed.txt`, which is
how a freshly rendered service can arrive before the code that builds what its
row says.
