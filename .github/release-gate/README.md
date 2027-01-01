# The release gate

**The claim: no definition a change makes is one the version still running cannot live beside.** Which version that is,
how many back must work and who approves an exception are
[ADR-440](../../docs/backend-architecture/adr/ADR-440-the-running-version-is-the-one-main-holds-and-the-one-a-release-serves-3043.md)'s.
A refusal names what breaks, whose it is, and the versions to roll instead, in order.

`release_gate.py` reads definitions as text, from two revisions of git, so it needs no build, no database and no
broker.

<!-- Removed with: Catalog, Inventory, Ordering, Payments, Shipping -->
`two_versions.py` runs the two versions themselves, for what a definition does not say: *The two versions on real
servers*, below.
<!-- /Removed with -->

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
what the change answers, so a request may only widen and an answer only narrow. A named schema is judged once for each
of the two, under its own name and the side, and its break names the first operation that meets it. The document is a
record because a host has to run to give one: `OpenApiRecord` holds it to the document served, in the suite of every
host that serves one, and leaves out the server's address and the examples.

**Nothing here lists a service.** Snapshots, records, documents and `.proto` files are found by their names, and an
owner is the directory a path sits in, so a new service is read from its first migration. The suite holds that every
folder of migrations has a snapshot the gate reads whole, and that every host that serves a document records it. A
service removed whole breaks no table and no stored value, since none of it is left to roll. Its RPCs, its contracts and
its document are refused, since their callers and consumers still run.

## An exception

`exceptions.json` is ADR-440's record. An entry has three members and no other:

```json
{
  "breaks": "schema Sample sample.Items.Count removed",
  "adr": "ADR-900",
  "approved": "https://github.com/<owner>/<repository>/issues/<n>#issuecomment-<id>"
}
```

`breaks` is the refusal's own text up to its colon, whole, so an entry can name neither a service nor a kind of break.
`adr` is the decision that says how the release is made, and `approved` links to where the owner approved it.

- **An entry counts only in the change that adds it.** The break and its entry land together, and after that `main` is
  past both. An older entry lets nothing through, so the same break made again needs an approval of its own.
- **An entry that matches no break the change makes is refused**, so the record holds only what it let through.
- **An excepted break is still named** beside the verdict. No rollout crosses it: `rollout` does not read the record.

## At a rollout

`rollout` holds the workload being rolled to what every installed release serves, its own stable track and any canary
among them. The older of the two revisions is the running version. Two releases of one service are compared as `check`
does, over that service's own folder, the building blocks, and the contract shapes and OpenAPI documents it records. Two
releases of different services are compared in the contracts, the `.proto` files and the routes both use.

- **What the roll does not carry is not judged.** Another service's change between the two revisions is that service's
  own roll to answer for.
- **A schema and a stored value bind the workloads that share them**, which are those whose descriptors name one
  service or host.
- **A contract and a `.proto` bind the releases that use them**, whichever of the two rolls first. A release uses each
  `.proto` its projects compile and each contract namespace its code names, both read from the revision it was built
  from. A stored vocabulary among the contracts binds any two releases that share a namespace. Whose record a contract
  is in does not matter, so two consumers of a third service's contract are held to it too.
- **An HTTP document binds its own host's releases, and a release whose code names one of its routes**, in the
  operations under that route. A route is read from a text that opens with its version, `v1/…`, and is not one the
  code maps, which it serves itself. One a caller puts together from smaller parts is not seen, nor is one that only a
  setting names.
- **A rollback is asked the other way round.** No migration is taken back, so the older tag has to live on what the
  newer release made. A peer ahead of the tag is asked the same way.
- **SQL written by hand is not named here.** `check` named it on the pull request that brought it.
- **No exception counts.** Rolling across one is an operator's change outside `deploy.yml`.

<!-- Removed with: Catalog, Inventory, Ordering, Payments, Shipping -->

## The two versions on real servers

`two_versions.py` starts one Compose stack and walks orders through it, from the gateway to the despatch
([§14.1](../../docs/backend-architecture/14-local-development.md)). The running version is the images `main`
published, and the change is the images built from its own tree:

1. The running version starts on its own schema and carries an order, so the tables hold its rows.
2. The change's migrators run. The running version restarts on the schema they leave and carries another order.
3. The running version places an order and stops. The change starts, finishes it, and carries one of its own.
4. The change places an order and stops. The running version starts again, as a rollback has it, and does the same.

It is refused where an order does not reach its despatch, where a host does not become healthy, or where an `_error`
queue holds a message after a walk. A service the running version has no image of is always the change's.

A change that adds an entry to `exceptions.json` breaks the running version by decision, so it is not run: it says
which decision and passes. Any other break in that change is then `release_gate.py`'s alone to find.

What it does not claim:

- **The two versions never serve at once.** Each step stops one before it starts the other, so an old caller of a new
  host, and two versions on one queue, are met by no step.
- **Only what an order's walk reaches is exercised.** A table, a message or an answer outside it has only its hosts'
  start to speak for it.
- **An order is carried over where the buyer has not yet read its despatch when the hosts have stopped.** One
  despatched while they were stopping counts too.
- **A changed cache entry starts no run.** The workflow's path filter reads schemas, stored vocabularies, contracts
  and `.proto` files, and the suite holds it to those.
- **`main`'s images lag its newest push** until that push has published them. Until then an image that push named first
  cannot be pulled, which fails the run rather than passing it.

<!-- /Removed with -->

## What the comparison does not claim

- **SQL written by hand in a migration is not read, nor is a check constraint over a new column judged.** `check` names
  each beside its verdict.
- **An HTTP surface with no document is not compared.** The BFF and the gateway serve none. What a document does not say
  is not read either: a rule a validator holds, a permission, and a member a schema types as plain text.
- **A keyword of a schema it does not know is compared whole**, so a looser `maxLength` is refused as a tighter one is.
- **A value that is read and misunderstood is not seen.** A new column an older replica ignores, or an enum stored as a
  number, breaks nothing it can read here.
- **A cached entry is not read**, nor is a new RPC or a new message type sent to a peer that does not have it yet, which
  is [ADR-026](../../docs/backend-architecture/adr/ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s.
- **Who approved an exception is not checked.** The gate holds that an entry links to an issue, a pull request or a
  comment, and that its ADR exists. Whether the owner said it there, and whether the ADR says what ADR-440 asks of it,
  is the review's.
- **A running version made ready is not recognised everywhere.** One whose code reads both types of a column, whose rows
  already satisfy a new constraint, or that no longer publishes a contract, still has the last step refused, because no
  definition says so. That step passes as an exception. A check constraint that only gains values in a list is seen.

## How it runs

`ci.yml`'s `pipeline-gate` job, a required check, runs the suite and then `check`: on a pull request's merge commit
against `main` under it, and on a push against `main` before it. `deploy.yml`'s `rollout` job runs `rollout` before its
first change to the cluster. That job has never been dispatched, since no cluster exists for it.

<!-- Removed with: Catalog, Inventory, Ordering, Payments, Shipping -->
`release-gate.yml` runs `two_versions.py` on a pull request whose paths its filter names, and it is no required check.
It does not run on a push, since `main`'s images are by then the change's own.
<!-- /Removed with -->

- `check --base <revision>` compares `--head`, `HEAD` unless named, with the running version. It exits 1 on a refusal
  and 2 on anything it could not read, which is never a pass.
- `history --since <revision>` says what `check` would have answered to each past push, a pull request's commits taken
  as one by their `PR:` trailers. It exits 0 however many it finds refused, and 2 on what it could not read. `--jobs`
  shares the range between processes.
- `rollout --workload <descriptor> --head <commit>` takes one `--served <descriptor>=<commit>` for each installed
  release, the one being rolled included, and a canary goes by its workload's descriptor. It exits as `check` does.

<!-- Removed with: Catalog, Inventory, Ordering, Payments, Shipping -->
`two_versions.py --base <revision> --old <images>` runs the two versions. `--base` is the commit whose Compose units
name the running version's images, and `--old` is where they are pulled from, `{}` standing for the name. It exits 1
on a break, or on a stack that does not start, and 2 on a record it could not read. It leaves the stack up.
<!-- /Removed with -->
