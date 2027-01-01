# The new-service scaffold

[§4.5](../../docs/backend-architecture/04-solution-structure.md) is the
specification for this directory; this file records what a developer needs at
the keyboard. One command creates a service:

```bash
python tools/new-service/new_service.py Yankee --port 5199
```

| | |
|---|---|
| `name` | The service, PascalCase. It becomes the namespace root, the project names, the database, the SQL schema, both connection-string keys and both Compose service names |
| `--port` | The host port the API publishes. **Required for an API render and refused for a worker** — a port is an allocation recorded in the service's own Compose unit, and a script that derived one would quietly disagree with a printed chapter. The run refuses a port another service already publishes, and one a host already listens on in the composite host's `composite.json` |
| `--worker` | Render §4.1's Worker host in place of an Api: `<Name>.Worker`, no OpenAPI document, no route group and no published port |
| `--pure-consumer` | Render §4.1's pure consumer, and imply `--worker`: seven projects, no Domain project, no outbox and no mapper |
| `--migration-id` | The `InitialCreate` id, and the base every later template migration is spaced from — one minute per entry in `TEMPLATE_MIGRATIONS`, in the order they apply. The default counts back from the current UTC time, so the last template migration is dated at the run and a migration the team adds next sorts after it. An id given here is used as it stands, so a recent one can date the last migrations ahead of the run; the tests and `--verify` pass a fixed one |
| `--repo-root` | Defaults to this script's repository |

It creates a tree under `src/Services/<Name>` and `tests/<Name>.*`, and it
edits the tracked files below. **They are named rather than counted, because
the count rotted quietly**: PR-11's design spec said four, this sentence said
five, #44's broker account made the truth six without either of them moving,
and #161's allow-list made it seven. What a reader can check is whether the
table matches `plan()`.

| | |
|---|---|
| `Platform.slnx` | the service's project entries, in alphabetical position |
| `deploy/compose/services/<name>.yml` | the migrator and host pair — created, not spliced. Lower case: the unit's file name is the service key's casing, not the PascalCase input, so `Yankee` renders `services/yankee.yml` |
| `deploy/compose/docker-compose.yml` | one `include:` line for that file |
| `deploy/compose/docker-compose.infra-only.yml` | both halves of that pair, excluded |
| `deploy/compose/docker-compose.stress.yml` | the host's trace-sampling entry (ADR-160) |
| `deploy/compose/.env.example` | the two §7.1 connection variables |
| `deploy/compose/rabbitmq/definitions.json` | the broker account the service authenticates as, since #44 |
| `deploy/compose/redis/users.conf` | the §8.1 Redis user the unit's connection strings name, its key pattern the host's `ApplicationName` |
| `src/Composite/Platform.Composite/Platform.Composite.csproj` | the host's aliased reference, since ADR-226's composite host runs every host from one table |
| `src/Composite/Platform.Composite/HostTable.cs` | the alias and the host's row, ahead of the gateway's |
| `src/Composite/Platform.Composite/composite.json` | the host's endpoint under `Hosts`, on the port its unit publishes; a worker's is allotted, as *The composite host* says |
| `src/Composite/Platform.Composite/Dockerfile` | the host's project files in the restore layer, and an API's port on `EXPOSE` |
| `deploy/compose/docker-compose.composite.yml` | the migrator by reference, and in the `composite` service the host's environment under `Hosts__<name>-<host>__`, an API's published port and the wait on the migrator |
| `.github/secret-scan/allowed/<tree>.txt` | one accepted-finding entry per credential-shaped literal the render carries, in the file covering that entry's tree, since #161 |

**The last one is the difference between a service that renders and a service
that can be committed.** §15.1's secret scan reads the working tree, so it
reads the tree this leaves behind, and it refuses a credential-shaped literal
nobody has written down a reason for. Catalog's literals all have an entry,
added by hand the day Catalog landed; a rendered service carries the same
literals under its own name and so under its own fingerprints. The scaffold
loads the real scanner, runs it over what it has just built, and writes an
entry per finding **the render introduced** — the fingerprints are the gate's
own, never a second implementation of which substring each rule matches, and
each shared file is scanned before and after so a finding that was already
there stays somebody else's. A suppression arriving for a credential the run
is not writing is the outcome the allow-list exists to refuse, and the
first version of this step could produce one.

**Run it on a clean worktree**, and undoing it is then two commands — the
generated tree is untracked and the edits above are tracked, so neither one
alone is enough. The Compose unit is on the `rm` line for that reason: it is
created rather than edited, so `git checkout` restores everything around it and
leaves it exactly where it was written:

```bash
rm -rf src/Services/Yankee tests/Yankee.* deploy/compose/services/yankee.yml
git checkout -- Platform.slnx deploy/compose/ src/Composite/ .github/secret-scan/allowed/
```

(`Yankee` rather than a `<Name>` placeholder because this is a `bash` fence and
the shell reads `<Name>` as a redirection, not as something to fill in. It
named `Ordering` at port 5101 until PR-18 made that a real service — at which
point the create raised `ScaffoldError` on a published port, and the undo,
followed literally, deleted the service that had just landed. A probe the
suite already uses cannot become a service later, which is the property the
example wanted all along.)

**The paths in that command are the whole of it.** `git checkout .` — the
same verb with no pathspec — is **not** the undo, and this file used to say it
was: it leaves every generated file in place, because they are untracked, and
it discards any unrelated tracked edit you happened to have. So the two forms
read alike and behave nothing alike, which is why the block above names the
files rather than the directory it is standing in. `git status` after a run
shows exactly the tracked files above and the new directories, and that list
is what the pathspec has to cover.

**A service that has been committed is taken out by
[`tools/remove-service`](../remove-service/README.md)**, which reverts the
edits in the table above and deletes the tree. Its suite renders a service
into a copy, removes it and compares the copy, with this table as the list of
files, so a row added here is a row it has to learn.

## What you get

[§4.1](../../docs/backend-architecture/04-solution-structure.md)'s five
service projects, three test projects and the `TestSupport` library — nine in
all, and §4.1 is explicit that the last is not a test project — with
everything the delivery plan has built into the template so far:
`DbContext` and conventions, the registrations of the building block's
`EfUnitOfWork` and connection factory, the
readiness checks, the §7.4 migrator host, the `InitialCreate` migration that
creates the schema and the `AddOutbox`, `AddInbox`,
`AddOutboxRetentionIndex`, `AddIdempotencyMarkers`,
`IdempotencyMarkerCommittedAtDefault`, `AddIdempotencyMarkerRowVersion`,
`AddOutboxTraceContext`, `OptimizeOutboxKeyForSequentialInserts`,
`KeyOutboxOnRandomId`, `DropInboxHandledAtIndex` and
`IncludeProcessedAtInClaimIndex` ones beside it, §9.4's
outbox with its dispatcher and allow-list mapper, §9.5's inbox filter, §8.5's
durable idempotency marker and the retention purge over all three of their
tables, the §9 bus
registration — a scaffolded host refuses to start without
`ConnectionStrings:RabbitMq` — §11.3's JWT validation and the test auth
scheme, both Dockerfiles, the Compose pair, and the architecture gates of
[§4.2](../../docs/backend-architecture/04-solution-structure.md).

**The `CommittedAt` default travels for a stronger reason than the table
it alters.** The column default and the SQL cutoff that reads it are two
halves of one guarantee, so a service scaffolded with the marker table and
without the default ages its rows on the writing pod's clock while the purge
ages them on the server's — the skew that migration exists to remove, shipped
to every new service by omission.

**And the last of them adds that table's `rowversion`, which the purge names
rather than derives.** `RetentionPurgeService` spells the column in both of
its marker statements — the candidate select and the delete that joins the
rows it returned — so a service scaffolded without the migration fails its own
purge with `Invalid column name 'RowVersion'` on the first pass.

The service builds and its tests pass before you have written a line, and
some of them run against real SQL Server and RabbitMQ containers:
the migrator's exit code, §7.1's two-key boundary, the readiness probe — 200
only once the bus connects — `EfUnitOfWork`'s commit, rollback and retry
semantics, the inbox filter's once-per-endpoint guarantee, §8.5's marker
committing with the work and vanishing with a rollback, the retention purge
over every table, and the outbox dispatcher's per-row isolation, attempt
cap and loud failure on a `Local` row with no registered handler.

**No file states how many.** A number of tests is one of the facts
[`docs/change-locality.md`](../../docs/change-locality.md) §2 lets no document
state in the present tense, so the count is measured, never read: render
`Yankee` at 5199 and run all three of its suites, and the container share is
the `Category=Integration` filter, which anyone can rerun. **Adding to an
earlier figure is not recounting it**: the total need not move by the number
of tests a change puts into the template, and a figure written down goes stale
on the next PR's clock rather than on its own.

**The outbox arrives wired and empty**, which is the state to expect: the
allow-list mapper has no entries, so every domain event this service raises is
local-only until somebody adds one (§9.3 makes translation opt-in for exactly
that reason), and no `IProjectionHandler` is registered, so no `Local` row is
staged either. The table, the dispatcher and the type map are all live.

## What you do next

The scaffold copies **no domain**. That is the point — it renders the wiring
every service needs and none of Catalog's `Product`, so nothing has to be
deleted before the real aggregate can be written.

1. Write the first aggregate, then **delete `AssemblyMarker.cs`** and
   re-anchor `ArchitectureTests` in `{Service}.Domain.Tests` and
   `{Service}.Application.Tests` on it.
2. Add the entity configuration and run `dotnet ef migrations add` — the
   generated snapshot already describes the model the service ships with,
   which is the outbox table and nothing else, so the first migration is the
   first aggregate's table and nothing else. Verified rather than argued: a
   scaffolded service was built, `migrations add` was run against it, the
   generated `Up` came out empty and EF's rewritten snapshot was byte-identical
   to the emitted one.
3. Add the first command or query. Four things come back, each with the one
   that needs it and each noted at the line concerned in the generated code —
   they are **not** a set to restore together:
   - **The first handler of either kind** brings the container wiring in
     `{Service}.Application.Tests.csproj`, and the test that the §6.2 scan
     produced a registration. That scan fails silently when lost.
   - **The first validator** brings the registration test for the validator
     scan, which fails silently in the same way, and re-anchors
     `AddValidatorsFromAssembly` on a type. A query-only slice has no
     validator and needs neither.
   - **The first query** brings `Dapper` to `{Service}.Application.csproj`,
     for §6.5's read side. A command-only slice must not add it: an unused
     package reference is a claim the project would not be making.
   - **The first domain event** brings §12.4's round-trip assertion, and with
     it a `JsonConverter` in `{Service}.Infrastructure` for any value object
     the event carries. This one is the least obvious and the most expensive
     to skip: a value object with a private constructor does not throw on the
     outbox's `Local` lane, it deserialises to its default, and the symptom is
     a projection running on a zero (§9.4).
4. Map the first endpoint in `Program.cs`, behind `RequireAuthorization()` at
   the group (§11.4) — fail closed, and let any deliberately public endpoint
   say `AllowAnonymous()` out loud. The permission it needs is a
   `{Service}Permissions` constant and a policy registered beside the other
   two `Add*` calls; add `AuthorizationPolicyTests` in the same change, which
   is what stops a policy name resolving to nothing.

Not in scope, and not silently missing: the gateway route (PR-17 builds the
gateway) and the Helm chart (PR-23).

**`--worker` renders §4.1's other host shape**: the same nine projects with
`<Name>.Worker` in place of `<Name>.Api` and `<Name>.Worker.Tests` in place
of `<Name>.Api.Tests`, no OpenAPI document, no route group and no published
port. Kestrel stays bound because §15.3's worker chart says the health
endpoint of §13.5 is the one listener a worker has, and the kubelet reaches
it without a Service in front of it. **`Shipping` is refused without
`--worker` and rendered with it.**

**`--pure-consumer` renders §4.1's third shape** and implies `--worker`: the
seven projects without `<Name>.Domain` and `<Name>.Domain.Tests`, and nothing of
§9.4's outbox or §9.3's mapper — no outbox table or its migrations, no
dispatcher, publisher or gauges, no collector and no mapper —
because §3.2 gives such a service nothing to publish. The inbox, the purge, the
marker table, the migrator, the probes and the bus stay. The render writes a
`NoDomainEventDispatcher` into the Application project, because §6.3's
`TransactionBehavior` still needs one, and the worker suite's architecture gate
holds its premise. Its broker account writes its own endpoints and the fault
exchanges and no contract. **`Notifications` is refused without it.** The mode
is four tables in `scaffold/`: `PURE_CONSUMER_OMITTED`, `PURE_CONSUMER_PATCHES`,
`PURE_CONSUMER_SPANS` — the third a cut from one anchor through another, each
bound exactly once — and `PURE_CONSUMER_MIGRATIONS`, the six outbox
migrations it skips, with the outbox entity cut from the designers and
snapshot.

## The composite host

[ADR-226](../../docs/backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)'s
composite host runs every host from one table, and names them in files the
default form never reads. A render joins each, in every shape, because a
worker is a web host too: `HostTableTests` in `tests/Platform.Composite.Tests`
owns what a host there needs, and each edit in `scaffold/composite.py` answers
one of its tests.

- **The row goes ahead of the gateway's.** `HostTable` starts its rows in
  order, as the units' `depends_on` gives the default form. A rendered unit
  waits on no host and no host waits on it, so the order asks for nothing but
  that the edge comes last.
- **An API listens on the port its unit publishes**, which the `composite`
  service publishes too. **A worker's port is allotted**, because it publishes
  none and `--port` is refused for it: the first above the highest port
  `composite.json` gives a worker's `Health` endpoint that no endpoint there
  and no unit takes. It is that file's own, as the ports of the workers
  already there are, and no chapter prints it.
- **The environment is read off the unit just rendered.** A key the
  `composite` service sets for every host with the unit's value is left to it;
  the rest are set under `Hosts__<name>-<host>__`, so the host keeps its own
  accounts (ADR-036) and the two forms cannot disagree on the day of the
  render. A unit edited afterwards moves its block by hand, as every host's
  does.
- **The migrator is the unit's own, by reference**, and the `composite`
  service waits on it.
- **The image's restore layer gains the host's project files**, which are the
  references its closure holds and never the migrator.

**The composite host's own suite takes a rendered host with no edit.**
`CompositeWorld`, the fixture that boots every row, reads each host's
connections from the composite Compose file, where the render wrote them, and
runs the migrator of each database named there through the service's
`<Name>.TestSupport` project, which the suite's project file references by
pattern. `UnitConnections` beside it owns both readings, and `HostTableTests`
fails on a database it finds no migrator for. A key a host needs beyond its
connections is still written in the fixture by hand, as the reference
services' are; a render has none. CI's `scaffold-build` job compiles the
composite host with a row for each shape, runs that guard and starts every
host.

**A tree without `src/Composite/Platform.Composite` has no such form, and the
step writes nothing there and says nothing**: ADR-226 makes the host an
option, and an adopter may have removed it. A tree with the project and
without one of the files above is refused, naming the file, and so is a
render that ships an `appsettings.json` for its host, which would owe a
`HostSettings` line and a port for each endpoint the file declares, and this
step was never shown how to allot those.

## What a rendered comment may say

A comment the scaffold writes itself — a replacement in `scaffold/patch.py`,
the marker and the Compose header in `scaffold/render.py` — names the section
or ADR that owns the mechanism, in one line, and nothing that argues. The
argument stays with its owner, and the service carries the citation. A
comment copied from Catalog unpatched is Catalog's, under
[`docs/style-guide.md`](../../docs/style-guide.md)'s *Comments* rule, so a
patch that only rewords a Catalog comment already true of any service is
removed rather than kept.

The suite judges both: the comment gate's own findings over the lines a render
writes that Catalog does not carry, and the rendered C#'s comment share
against its `COMMENT_CEILING`.

## A scaffold commit is the scaffold's output

A new service's first pull request holds this script's output as a commit of
its own, committed as the scaffold left it, which `--verify` proves; the
service's own commits follow it. `--verify` proves the render is the
scaffold's output; what that output says is reviewed with the scaffold change
that writes it, where that change lands — a new mode with the first service
rendered with it.

`--verify` is the proof. It reads the service's name, host, port and
migration id from what a commit added, renders them into a temporary copy of
the commit's parent with the scaffold that parent carried, and compares every
path the render writes or the commit changes, byte for byte once line endings
are set aside:

```bash
py -3.14 tools/new-service/new_service.py --verify 1330651c
```

(`1330651c`, Shipping's scaffold commit, rather than a `<commit>`
placeholder, which this `bash` fence would read as a redirection; give it
the commit to prove.) It exits non-zero on a difference that
[`known-differences.txt`](known-differences.txt) does not list, and on a
listed one the render reproduces. That file records, as of each commit it
names, what this rule would have refused; a commit after the rule adds no
line to it. The check reads history, so a shallow clone refuses it.

Running the parent's scaffold runs that tree's Python, so `--verify` holds it to
a rule modelled on `load_scan_gate`'s, which `render` and `vouch` in
[`scaffold/reproduce.py`](scaffold/reproduce.py) own: the parent must be in the
history of `origin/main` as the repository this script shipped with fetched it,
never as `--repo-root`'s did, whose `origin/main` its owner names, and its tree
is then read from that repository; or carry `tools/new-service/`, the secret
scan and Catalog's template files as this script's own checkout has them, byte
for byte once line endings are set aside, with no link on the way to any.
Anything else is refused before it runs: a commit on a pull request branch is
the author's code, and the pull request's diff need not show it. The scaffold
runs with none of the caller's environment but `SYSTEMROOT`, which Windows'
interpreter needs to start, and reads no `__pycache__` the tree carries.

## The tests

```bash
cd tools/new-service && py -3.14 -m unittest        # Windows
cd tools/new-service && python3.14 -m unittest      # elsewhere
```

Stdlib `unittest`, no dependencies, and **the version by name rather than
whatever `python` resolves to** — `.harness/python-version` names it and both CI
jobs pin it. A newer interpreter locally is the hazard rather than an older one:
it accepts APIs the pinned one lacks, so the suite goes green on code CI cannot
run. `Path.read_text(newline=…)` cost a CI round exactly that way while CI pinned
a version without it, which is why the version is spelt into the command instead
of being mentioned underneath it.

The tests of `--verify` against Shipping's scaffold commit read this repository's
history. A copy without it, a shallow clone or an unpacked archive, skips those
and runs the rest. Where `CI` is set they fail instead, so the check cannot switch
itself off there.

The suite runs against the **real repository**: `plan()` renders from the checkout
and returns a value, and `apply()` is the only thing that touches disk — which
is why they can. That is deliberate. The design
has no template directory — the template is Catalog itself, so there is one
copy of the wiring rather than two that drift — and the risk it accepts is
that Catalog moves under the script's anchors. Only rendering the tree that
actually exists catches that.

**A fork that has removed Catalog renders from `template/` in this directory**
([ADR-446](../../docs/backend-architecture/adr/ADR-446-removing-catalog-leaves-the-scaffold-its-template-3032-amending-adr-439-and-adr-443.md)).
`tools/remove-service` writes it as Catalog goes: each file a render copies, at
the path it had with `.tmpl` after its name, and `shared.json`, which holds
Catalog's own block of `.env.example`, its broker grant and its Redis user.
`scaffold/freeze.py` writes the two and `scaffold/template.py` reads them. There
they are yours to edit: a change to a building block that a new service has to
follow is made in them as well. This suite renders from them in such a fork, as
it does from Catalog here.

So a Catalog change that breaks the scaffold fails here, loudly, naming the
file. If it does, reconcile `scaffold/` with the template in the same
change: a file added under `src/Services/Catalog` has to be classified as
template or slice, and the script will not guess.

**A credential-shaped literal added to the template refuses the run the same
way**, and for the same reason. `SCAN_REASONS` gives one sentence per finding
§15.1's scanner reports over a render; a finding no row explains raises
`ScaffoldError` naming the file, the line and the rule, because a reason this
script invented would be a suppression nobody wrote — which is the one thing
the allow-list's README says it must never hold. The refusals
are in `RefusesToRun` beside the unclassified-file ones, which is where they
belong and where they were not: the paragraph above stated this property for a
release while nothing exercised either raise.

**And `.github/` missing is the only thing the step is quiet about.** A
checkout with that directory and without the scanner, or without its
allow-list, refuses — it is a real tree, and rendering into it produces a
service CI will not take.
