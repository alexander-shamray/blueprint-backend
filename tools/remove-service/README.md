# The remove-service tool

[ADR-062](../../docs/backend-architecture/adr/ADR-062-the-domain-is-a-reference-implementation.md)
tells an adopter to replace the reference services, and
[the scaffold](../new-service/README.md) only adds them. This is its inverse:

```bash
python tools/remove-service/remove_service.py Yankee --dry-run
python tools/remove-service/remove_service.py Yankee
python tools/remove-service/remove_service.py --all
```

| | |
|---|---|
| `name` | The service as it is spelt under `src/Services`, PascalCase |
| `--all` | In place of a name: every service there is, which leaves the empty platform |
| `--dry-run` | Print what would be deleted and edited, and what still names the service, and change nothing |
| `--repo-root` | Defaults to this script's repository |

It deletes `src/Services/<Name>`, every `tests/<Name>.*` directory and the
service's Compose unit, and it reverts each edit the scaffold makes to a
shared file, ADR-226's composite host's among them. **Which files those are
is the scaffold README's table**, and the
suite reads that table: it renders a service, removes it, and compares the
whole tree. A shared file the scaffold learns to edit fails that comparison
until this tool learns to revert it. The tool holds its own list in code, and
the table is what that list is checked against.

**It then prints the files it searched that still name the service**, but for
those that name one on purpose, which it only counts.

The search skips what is not part of the tree or cannot be read as text:
`.git`, `bin`, `obj`, `node_modules`, `artifacts`, `TestResults` and
`.remember`, the sibling worktrees under `.claude/worktrees`, a file over 2 MB
(`MAX_MENTION_BYTES`) and a file that is not UTF-8. The last two are counted
and reported as "Not searched", so neither a list nor a "Nothing else names"
line is read as complete when files went unread. Removing Catalog also leaves out
`tools/new-service/template/`, where every file names it on purpose.

## Which file may name a service

**A file may go on naming a removed sample service only where the name wires nothing.** That is so for
([ADR-447](../../docs/backend-architecture/adr/ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)):

- a document, but for one that goes with an artefact: a runbook whose alert goes, a protocol, the README beside what is
  cut, and a service's own rows and paragraphs of `docs/personal-data.md`;
- a record kept as it was written;
- this tool, the scaffold that renders from Catalog, and the harness;
- a suite that makes up a tree or a row under the name, and proves the same without the service;
- a comment or an example;
- a word that is not the service, as the broker's exchange and `StackExchange.Redis` are.

[`on-purpose.txt`](on-purpose.txt) lists those files. A file `.harness/manifest.json` lists is the harness's and needs
no line. Every other file is the tool's to cut, and [`owed.txt`](owed.txt) lists the ones it does not cut yet, each with
the part of the work that will. The longest path of the two decides for a file, so one line can take a file out of its
directory's. The suite removes every service from a copy of this repository and fails on a file neither list covers, on
a line no file needs and on a path in both, so a new file that names a service needs a line only where no directory's
covers it.

## What it refuses, and what it skips

- **A refusal writes nothing**, under `--all` too: each removal reads what the one before it left, so all of them run
  first in a temporary copy of the tree. The name must be a directory under
  `src/Services`, and the solution folder and the Compose include must each be
  found once. A splice found twice is refused too: the tool removes one and will
  not guess which.
- **A splice the service no longer carries is skipped and reported.** The
  reference services were rendered once and edited since, so Payments,
  Shipping and Notifications have no Redis user, and removing them says so
  rather than failing.
- **Half of a Compose pair is refused**, because §14.1's rule is a migrator
  and its hosts, one or both, gated on it (ADR-118).
- **The composite host loses every host the service has**, an Api, a Worker
  or both: each one's reference, `HostSettings` line, alias, row, subtree in
  `composite.json`, keys, published port and project files in the image.
  **Every service the composite Compose file extends from the unit goes with
  them**, a simulator as well as the migrator, and the `composite` service's
  wait on each, because the unit they are read from is deleted. A tree
  without `src/Composite/Platform.Composite` has no such form and nothing is
  looked for; a tree with it and without one of its files is refused. `composite.json`
  loses each client of a caller's that dials a port of the service, and keeps
  Shipping's `AddressSource`, which is Shipping's own setting.

- **A `.proto` that a remaining project compiles is kept**
  ([ADR-443](../../docs/backend-architecture/adr/ADR-443-remove-service-keeps-a-proto-a-caller-compiles-3032-amending-adr-439.md)).
  Shipping compiles a contract out of its owner's directory, and a hop of the BFF's with no part of its own would too.
  The file
  moves to `src/BuildingBlocks/Common.Contracts/Protos/<Service>/`, beside the
  other contracts that stay, and each project file that links it and each
  Dockerfile that copies it follows. The caller still builds, and calls a host
  that is no longer there until you point it at another or delete the hop. A
  kept file goes with the last project that links it.
- **The service's contracts go with the last code that names them**
  ([ADR-459](../../docs/backend-architecture/adr/ADR-459-a-removed-services-contracts-go-with-the-last-code-that-names-them-3032-amending-adr-443.md)).
  A consumer names an event by its type, so `Common.Contracts/<Service>/` stays while any C# under `src`, `tests` or
  `tools` names a type of it, and so does a contract that one of those is made of. Each removal asks this of every
  service already gone, so the one that takes the last consumer takes the contracts too, with their samples and their
  recorded shapes under `tests/Platform.IntegrationTests/Contracts/<Service>/`.
- **The map of personal data loses the service's rows.** `docs/personal-data.md` loses each row whose owner is the
  service, whose chart value is one of its chart, or whose last cell ends in `<!-- Removed with: <Service> -->`, and
  each paragraph marked as a block.
- **The BFF loses its part of the service**
  ([ADR-454](../../docs/backend-architecture/adr/ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md)).
  Each file under `src/BFF` that says `Removed with` on its first line goes, and so do the BFF's link to the service's
  `.proto` and the line of its Dockerfile that copies it. `Program.<Service>.cs` holds what the host registers and
  maps for the service, behind partial methods that `Program.cs` calls. Notifications and Inventory have one such part.
  Catalog has two, the checkout's quote with the assistant's product tools, and the image upload. Ordering has two, the
  customer's regular purchases, which the assistant and the fridge scan read, and the order projection. In the BFF's
  Compose unit and in the composite form, the keys only the part reads stand between `# Removed with: Notifications`
  and `# /Removed with`.
- **The order projection goes with Ordering, whichever service publishes the event**
  ([ADR-456](../../docs/backend-architecture/adr/ADR-456-the-bffs-order-projection-goes-with-ordering-3032-amending-adr-452-and-adr-454.md)).
  Its migrations go with it, each with the model beside it, and the snapshot and the models that stay lose its rows.
  `bff-svc` loses each contract context the BFF's bus no longer names, with the grant written out as one list of names.
  A directory under `tools/` whose `EntryPoint.cs` says `Removed with` goes whole, with its line of `Platform.slnx`;
  `tools/bff-replay` is the one there is. **A database that had the projection keeps its tables**, and they hold
  customers' orders. The release before still reads and erases them, so drop them only once none of its replicas is
  left, and then at once, since an erasure the new release answers does not reach them: `bff.OrderLines`,
  `bff.OrderRefunds`, `bff.OrderProposals`, `bff.OrderPriceProposals`, `bff.Orders`, `bff.ErasedOrders`,
  `bff.ProductNames` and `bff.Products`, in that order. Delete the five queues beside `bff-privacy` then too, with
  whatever is left in them.
- **The BFF's erasure goes with Privacy**
  ([ADR-457](../../docs/backend-architecture/adr/ADR-457-the-bffs-erasure-goes-with-privacy-and-its-bus-stays-3032-amending-adr-454-and-adr-456.md)):
  the queue, the handlers, the report, and what each part adds to an erasure. `bff-svc` loses the exchange it reported
  to as it loses a context. The audit rows stay, and a save still reads them. **Nothing erases a customer's saved
  addresses any more**, so what answers an erasure in your platform has to delete from `bff.SavedAddresses`, and the row
  of `docs/personal-data.md` that says it is deleted is yours to correct until then. On a broker that ran the release
  before, delete the queue `bff-privacy` once none of its replicas is left.
- **The BFF keeps its bus with nothing on it**, where neither Ordering nor Privacy is left: it logs in as `bff-svc` and
  owns its own names, and the first consumer you add is a file beside it. Its releases then declare no `consume` signal,
  since a rollout has no such series to judge.
- **The BFF's own grant goes with the last hop that presents it**
  ([ADR-455](../../docs/backend-architecture/adr/ADR-455-the-bffs-own-grant-goes-with-the-last-hop-that-presents-it-3032-amending-adr-454.md)).
  Those are Catalog's and Inventory's, so what registers, sets and proves the credentials says
  `Removed with the last of: Catalog, Inventory`, on its first line or on a block's. Once no file left under `src/BFF`
  attaches `ClientCredentialsHandler`, the realm loses the `web-bff` client, and the BFF's two releases state
  `clientCredentials: false` and hold no Secret of it.
- **A shared test project loses what needs the service**
  ([ADR-439](../../docs/backend-architecture/adr/ADR-439-remove-service-cuts-the-shared-test-projects-and-ci-removes-each-service-3032-amending-adr-102.md)).
  A shared project is one under `tests/` whose directory carries no service's
  name. Its project file loses each item that includes a removed path. A C#
  file that uses a namespace of the service's projects is deleted, and so is
  each file of that project that uses a top-level type only a deleted file
  declared, until none is left to add. Every one is printed with the other
  deletions.
- **A test that needs the service only at run time says so on its first line**:
  `// Removed with: Payments, Shipping` names each service the file goes with, in
  a shared project or in another service's own. A file that opens `// Removed with the last of:` stays until none of
  them is left, as a block of Compose's README does.
- **`Common.Infrastructure.Tests` logs in to the broker as the BFF and reads the Redis rules from ADR-288's example**,
  neither of which a removal takes. What logs in as Privacy goes with Privacy: the shared fixture's part that binds its
  queue, and each holder's suite that waits for a completion there. The other services' own handlers stay, and so
  do their other tests.
- **A fixture several services share keeps the part of each service
  in a file of its own**, behind a partial method (`CompositeWorld.Shipping.cs`), so the part
  goes and the call to it compiles to nothing.
- **Another service's own test project is cut as a shared one is**, though none
  uses a peer's types today, so only the `Removed with` line takes a file from one.
- **A test project whose every file needs the service is refused**, since
  removing it would leave a suite that proves nothing.

- **Catalog leaves the scaffold its template**
  ([ADR-446](../../docs/backend-architecture/adr/ADR-446-removing-catalog-leaves-the-scaffold-its-template-3032-amending-adr-439-and-adr-443.md)).
  What a render copies moves to `tools/new-service/template/`, which
  [the scaffold's README](../new-service/README.md) describes, and the files a render creates there are byte for byte the ones they were.
  The tool renders each kind of service from the kept files before it writes any, and refuses where one does not.
- **The last service leaves an empty `src/Services/.gitkeep`**, because the composite image and several suites read
  that directory and git keeps no empty one.
- **The secret scan's allow-list loses each entry whose literal went**, and keeps each whose literal stands, one under
  the service's own heading included. The scan refuses an entry that matches nothing.
- **The service leaves the lists of holders an erasure request waits for**
  (ADR-092): Compose's, the composite form's, the Helm smoke's and Privacy's
  test factory's. A deployment's own `privacy.responders` is its values file's,
  so whoever runs one takes the name out there.
- **The composite form's stress override loses the keys of its hosts.**
- **`ci.yml` loses the service's legs, filter, output and shard.** A leg of the images matrix goes with its Dockerfile,
  and a filter goes, with its output and its comment, once no leg reads it. Another filter loses its lines for a
  removed path. The integration shard that selects the service's suites goes, and so does its exclusion from the other
  shards, which then run what else it selected. `dependabot.yml` loses the removed directories.
- **An alert goes when the removal takes the last source of a metric it reads**
  ([ADR-448](../../docs/backend-architecture/adr/ADR-448-a-removed-service-takes-the-alerts-only-it-could-raise-3032-amending-adr-447.md)),
  and so does a dashboard panel. An alert that waits for its signal has no source, so it goes by the service's name at
  the front of its metric. With an alert go its promtool cases, its runbook, where no other alert names that one, and
  the runbook's game-day script or reason for having none. A link to a deleted runbook from one that stays becomes
  plain text.
- **`deploy/observability/removed-runbooks.txt` lists the deleted runbooks** the observability chapter still names, and
  the observability gate excuses those. Take a runbook out of the chapter and the gate asks for its line to go too.
- **An alert, a runbook or a panel that serves every service stays**, with a sample service as its example.
- **The game days go with Catalog or Ordering, and the order walk with any service an order passes**
  ([ADR-460](../../docs/backend-architecture/adr/ADR-460-a-run-that-places-an-order-goes-with-the-services-an-order-needs-3032-amending-adr-448.md)):
  `tools/game-day/` with its workflow, and `walk-an-order.sh` with its step of `compose.yml` and the release gate's run
  of two versions, whose check is that walk. The runbooks that stay then have no game day. Until the game days go, a
  suite of theirs that reads a removed service's scenario goes with it.

- **The cluster run goes with any service it cannot do without**
  ([ADR-461](../../docs/backend-architecture/adr/ADR-461-the-cluster-run-goes-with-any-service-it-cannot-do-without-3032-amending-adr-447.md)):
  `tools/cluster/` with its workflow, its pins and its place in `ci.yml`'s loop of suites. Exchange and Privacy are the
  two it runs without, and Privacy's values leave `releases.json`. What the charts do on a cluster is then yours to try.

- **A load run loses its journey and keeps its engine**
  ([ADR-450](../../docs/backend-architecture/adr/ADR-450-a-load-run-is-an-engine-and-a-journey-and-a-removal-takes-the-journey-3032-amending-adr-448.md)).
  The SLO and stress runs each drive a `journey.js`, whose first line names the services it needs, as a shared suite's
  does. When one of them goes, the text of `no-journey.js` takes the journey's place and the run refuses to start until
  you write one, since a run that drives nothing would pass. The files beside it that say `Removed with` on their first
  line go too, and so does what the observability README says of them. A service whose series a run only reads takes
  that reading, and the journey stays.

- **A third party's stand-in goes with the service that speaks to it**: its simulator, with the program behind it and
  that program's tests, its protocol's document and page under `docs/protocols/`, the Compose override that starts it,
  and the workflow that builds it. Each says `Removed with` on its first line, and a README or a project file that does
  speaks for its directory. The protocols' README loses the row of a document that went. The SMS provider's simulator
  and document stay, since Keycloak sends sign-in codes through them; its page is Notifications' and goes. Dependabot's
  mirror of the stack's images loses each image that only a removed Compose file pinned.
- **A gateway cluster that dials the service's hosts and no other goes**, by the address and not by its name, and its
  routes go with it, from the route file and from the composite host's ports. So does what those routes alone named: a
  permission of `GatewayPermissions`, and a rate limiter with its registration, its budget and the budget's stress
  value. The `anonymous` and `authenticated` limiters stay with no route left, since a deployment's own routes name
  them. A comment that opens a route goes with it, so one that serves every route belongs above `Routes`.
- **The gateway's suite keeps what proves the edge.** A file of one service's routes says so on its first line, as any
  shared suite's does, and a test of the edge itself uses `ProbeRoute`'s, which no removal touches. The tool takes the
  service out of the suite's lists written by hand. What only a route an operator may stop can show goes with Privacy,
  which has the only such routes.
- **Every other Compose unit stops waiting for what the service's unit defined**, the gateway's among them. A wait on
  a service no file defines fails the whole model.

- **The realm loses the permissions nothing left names**: a role of `commerce-api` that the service's code or its
  client's scope named, once no other C# under `src/` names it in a literal and no client that stays is capped at it.
  So `catalog:write` goes with Catalog, as the BFF's upload route, which also names it, does. The service's own
  clients go, `<name>-api` and `<name>-worker`, with their accounts and scope mappings, and so does a login spelt as
  the service, `privacy`. `demo` stays, with whatever roles are left. The export is written out again as JSON, which
  puts its few one-line lists on a line each.
- **The lists that repeat the realm follow it**: the table of logins in Compose's README, and the clients, roles and
  grants that `RealmImportTests`, `RealmClientTests` and
  `KeycloakIdentityTests` name a line each.
- **Compose's README loses the blocks that are the service's**: its recipe for a run on the host, its calls and what
  is said of its permissions. A block opens with `<!-- Removed with: Payments -->` on a line of its own, which names
  services as a file's first line does, and closes with `<!-- /Removed with -->`. One that opens with `Removed with the
  last of:` stays until none of them is left, as the table of seeded products does for Catalog's and Inventory's
  seeders. The gateway's recipe loses its line for the service's cluster. Blocks do not nest, and one never closed is
  refused. The README stays one file because chapters, runbooks and the seeders' tests cite it by path and heading.
- **The object store goes with Catalog**, whose images are all it holds
  ([ADR-458](../../docs/backend-architecture/adr/ADR-458-the-object-store-goes-with-the-upload-it-is-for-3032-amending-adr-447.md)):
  Compose's store, its set-up and its edge with their volume and their images in the mirror,
  `deploy/compose/object-store/`, the check of a deployed store under `deploy/objectstore/` and its workflow. The BFF's
  upload route goes with them, and its release then states `objectStore.enabled: false`, declares no such capability
  and is on no list of the library chart. **A deployed bucket is not the tool's to empty**: it holds what sellers
  uploaded until whoever runs it deletes it, with both credential pairs.

- **What the broker's directory offers a service outside the platform goes with the service that offers it.** A page of
  `deploy/compose/rabbitmq/` that says so on its first line goes, with the grant beside it that has its name and the
  README's rows that link either. A page that stays keeps the words of a link to one that went.
  `outside-service.json` stays and loses the service's events, so it still passes the
  permission gate. The gate's suite keeps the cases of the service's account in `test_reference_services.py` and those
  of such a grant in `test_outside_picking.py` and `test_outside_responder.py`, which say so on their first line too.
- **Both service tools' own suites stand with any service gone.** A case that asks about the reference services is in
  `test_reference_services.py`, which says so on its first line and goes with the first of them. Two cases that stay,
  `KeptProtoTests`' last and `ScanTests`', ask about whichever services the tree has, an adopter's own included, and
  check nothing where it has none. Where Catalog is gone, each suite renders from the template its removal left.
- **A chart goes with its descriptor.** Each file of `deploy/canary/deployables/` names the tree its chart deploys, so
  the ones under the service's tree go, both of a service with two releases, with their charts and the umbrella's
  dependencies. A chart that stays loses the removed workloads from its `ingressFrom` and `egressTo`, and a list left
  with none is written `[]`. The gateway's chart loses the routes, permissions and limiters its list repeats from the
  image.
- **The Helm smoke run asks each service's questions in a file of its own**, `deploy/helm/smoke/<service>.sh`, which
  says so on its first line and goes with the service, as `deploy/canary/test_reference_services.py` does. `smoke.sh`
  and the rest of the canary's suite aim every general case at the gateway's and the BFF's charts, which no removal
  takes. `deploy/canary/test_bff_consumers.py` goes with the last of Ordering and Privacy, as the BFF's consumers do.
- **The library chart keeps what one service asks of it in a file of its own**, `_<chart>.tpl` under
  `deploy/helm/common/templates/`, which says so on its first line and goes with the service
  ([ADR-451](../../docs/backend-architecture/adr/ADR-451-the-library-chart-keeps-a-services-part-in-a-file-of-its-own-3032-amending-adr-447.md)).
  `_parts.tpl` lists the parts and the charts a shared setting is for, a chart a line, and loses those lines. The smoke
  run refuses a part on no list and a line with no part. What a chart asks of a deployment is its own `README.md`'s,
  so `deploy/helm/README.md` names no service.
- **The appendix's table of messages keeps the service's row**, since the tool edits no appendix, and
  `.github/messaging-gate/removed.txt` gets a line that excuses it
  ([ADR-452](../../docs/backend-architecture/adr/ADR-452-the-messaging-gate-excuses-the-row-of-a-removed-service-3032-amending-adr-447.md)).
  An event that only the BFF's files which went consumed gets a line too, `Web.Bff consumes OrderPlaced`, since the
  BFF's row stays.
  A shard of CI that no suite left in the tree answers goes too, with its exclusion from the other shards.

`gates_after.py` runs the gates that judge what the tool cuts, and the domain-name gate, which reads the services that
are left, on the tree a removal left. Each has to pass, and then to refuse a mistake planted for it, so that a gate
which reads nothing there is not taken for a green one. One of them is Compose's own reading of the model, so it needs
the `docker` command, though no daemon. `removal-build` runs it after every removal, and again with `--built` once the
solution is built: that runs the gateway's `RouteConfigurationTests`, which has to refuse a planted route, the
declared-reference gate, which reads what a restore recorded and has to refuse a service with no project, the
BFF's build, which has to refuse a link to a contract that is not there, the BFF's `ProjectionModelTests`, which
have to refuse a snapshot that is not the model's, its `RetentionMapTests`, which have to refuse a window that the map
names and its type lacks, and `ContractShapeTests`, which have to refuse the record of a contract that is gone. With
`--charts` it runs the Helm smoke, which needs Helm 3 and Bash and so stands apart: it has to refuse a fence opened to
a workload no chart renders, a line for a part of the library chart that is gone, and a release that declares a grant
its host never presents. With
`--tools` it runs the scaffold's suite and this tool's `test_remove_service.py`, which have to refuse a composite host
whose last row ends in a comma. With `--containers` it runs, over
a real broker and a real Redis, the suites of the accounts §14.1's files declare, which have to refuse a Redis user
granted everything and a broker grant cut too far, and the composite host's `CompositeHostTests`, which have to refuse a
database that the Compose form gives a host and nothing migrates.

`cases.py` prints what CI's `removal-build` job removes, one case a job: each
service under `src/Services`, and then `--all`. On the empty platform that leaves, the job also
renders an API service, a worker and a pure consumer, and builds and tests
them. A service that has to wait for its tests goes in its `PENDING`, which is
empty and which holds the combined case back while it is not. On the empty platform there is no case, and the job is
skipped until a service is there. A tree where it reads no service and finds no `.gitkeep` is refused.

## What it does not do

**Nothing checks that the tree is clean.** Run it on a clean worktree: the
deletion is a `rm -rf`, and `git restore` is the only way back. Allow-list
entries the scaffold wrote go with the service's block; entries a person wrote
for the service's own trees go too, and a comment above one stays and appears
in the list of mentions. The block ends at the first blank line after its
entries, so an entry added by hand below that stays.

Stdlib only. `cd tools/remove-service && py -3.14 -m unittest`
runs the suite, which copies the template and the shared files into a temporary
directory, and once the whole repository, and never edits the checkout.
