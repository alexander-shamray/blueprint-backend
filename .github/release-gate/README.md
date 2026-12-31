# The release gate

**The claim: no definition a change makes is one the version still running cannot live beside.** Which version that is,
how many back must work and who approves an exception are
[ADR-440](../../docs/backend-architecture/adr/ADR-440-the-running-version-is-the-one-main-holds-and-the-one-a-release-serves-3043.md)'s.
A refusal names what breaks, whose it is, and the versions to roll instead, in order.

It reads definitions as text, from two revisions of git, so it needs no build, no database and no broker. It does not
run the running version, and *What it does not claim* says what only that can find.

## What it reads and refuses

| Definition | Read from | Refused |
|---|---|---|
| Schema | Each EF Core model snapshot at both revisions, and the migrations only the change has | A table or column the running version still maps, removed or renamed; a type it cannot read and write; a column that may now be null, or no longer may; a required column with no default, or its default taken away; a key, a unique index or a foreign key its rows may not satisfy; a check constraint over columns it already writes |
| Stored values | Every enum a column stores by name, `HasConversion<string>()`, and every class of string constants in `Common.Contracts` | A member the running version writes, removed, or its text changed; a member it does not declare, where the change also writes it |
| Messages | Every `contract-shapes.json` ([§12.6](../../docs/backend-architecture/12-test-strategy.md)) at both revisions | What `ContractShapeTests` calls a break, judged against the running version's record, so replacing the record in the same change hides nothing |
| gRPC | Every `.proto` under `src/` | An RPC, a message, a field number or an enum number removed, or a field or an RPC changed in type |
| HTTP | Every `tests/<Host>.Tests/openapi.json`, the document the host's suite records | What a caller sends, narrowed, and what it reads, widened: an operation, a parameter, a member or a success answer removed; a member newly required of it, or no longer always there for it; a type, a format, a null or an enum value the other side does not take |

**The snapshots are compared, not the migrations.** A column the running version's snapshot no longer maps may be
dropped, which is the last step of an expand and contract, and a column dropped and made again in one change is no
change. The migrations are read for one thing a snapshot does not hold: whether a new column's default stays in the
database.

**A value is refused where it is written, not where it is declared.** The order that avoids the break is a version that
declares and handles the value and then one that writes it, and both of those pass. A use counts as a write where the
member is assigned, returned, a branch's result, a call's argument or SQL's new value, and as a question in a comparison
or a pattern. A tuple and a `nameof` are judged by where they stand. A call that only asks is taken for a write.

**A document is judged from its caller's side.** A caller of the running version sends what it always did and reads
what the change answers, so a request may only widen and an answer only narrow. A named schema is judged once for
each of the two, under its own name, and its break names the first operation that meets it. The document is a record
because a host has to run to give one: `OpenApiRecord` holds it to the document served, in the suite of every host
that serves one, and leaves out the server's address and the examples.

**Nothing here lists a service.** Snapshots, records, documents and `.proto` files are found by their names, and an
owner is the directory a path sits in, so a new service is read from its first migration. The suite holds that every
folder of migrations has a snapshot the gate reads whole, and that every host that serves a document records it. A
service removed whole breaks no table and no stored value, since none of it is left to roll. Its RPCs, its contracts and
its document are refused, since their callers and consumers still run.

## What it does not claim

- **SQL written by hand in a migration is not read, nor is a check constraint over a new column judged.** `check` names
  each beside its verdict.
- **An HTTP surface with no document is not compared.** The BFF and the gateway serve none. What a document does not say
  is not read either: a rule a validator holds, a permission, and a member a schema types as plain text.
- **A keyword of a schema it does not know is compared whole**, so a looser `maxLength` is refused as a tighter one is.
- **A value that is read and misunderstood is not seen.** A new column an older replica ignores, or an enum stored as a
  number, breaks nothing it can read here.
- **A cached entry is not read**, nor is a new RPC or a new message type sent to a peer that does not have it yet, which
  is [ADR-026](../../docs/backend-architecture/adr/ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s.
- **A running version made ready is not recognised everywhere.** One whose code reads both types of a column, whose rows
  already satisfy a new constraint, or that no longer publishes a contract, still has the last step refused, because no
  definition says so. That step passes as an exception. A check constraint that only gains values in a list is seen.

## How it runs

CI runs the suite. No workflow runs `check` yet:
[#3043](https://github.com/alexander-shamray/blueprint-backend/issues/3043) brings it with the record of exceptions
ADR-440 asks for, since without one a deliberate break could not pass.

- `check --base <revision>` compares `--head`, `HEAD` unless named, with the running version. It exits 1 on a refusal
  and 2 on anything it could not read, which is never a pass.
- `history --since <revision>` says what `check` would have answered to each past push, a pull request's commits taken
  as one by their `PR:` trailers. It exits 0 however many it finds refused, and 2 on what it could not read. `--jobs`
  shares the range between processes.
