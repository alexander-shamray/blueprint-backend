# The declared-reference gate

**The claim: no service project declares a project, a package or a shared
framework that its row of
[§4.2](../../docs/backend-architecture/04-solution-structure.md#42-the-dependency-rule)'s
table does not allow, whether or not any code uses it.** The architecture
tests beside it read the references a compiled assembly carries, and the
compiler writes none for a reference nothing uses; this gate reads the ones
the project declares. §4.2 owns the rule and why it takes both.

## What it reads

- **Every project under `src/Services/`**, found by walking the tree, so a
  new service is judged without being named here. Its layer is the last part
  of its name, and a project whose path is not the one §4.1 gives a layer of
  the table is a finding, not a skip.
- **`artifacts/obj/<project>/project.assets.json`**, what a restore records:
  the project's own references apart from the transitive ones, those an
  imported props file adds included.
- **The project file**, for the references it spells out with no condition.
  Each must be in the restore's record, so a stale restore, or a record whose
  shape NuGet changed, is a finding and not a project that declares nothing.

## What it refuses

`ROWS` in the script holds a row per layer, and `Worker` has the host's.

- **A project reference, in every row**, is held to an allow-list: the
  service's own layers the table names, and the building blocks a service is
  built from. It is matched by path, so a test library named like either is
  neither.
- **A package, in the rows that are allow-lists**: Domain, Application and
  Migrator. The lists differ from the emitted ones on purpose. Every Domain
  project declares the analyser that holds §5.4's clock rule, which runs in the
  compiler and is no reference of the assembly. Every migrator
  declares `Microsoft.EntityFrameworkCore.Design` and emits no reference to
  it, and what a service's Application may use of a package brought by
  another is the emitted list's question.
- **A shared framework, in those same rows**, beyond the base one, which is
  how ASP.NET arrives without a package.
- **A tree it cannot judge**: no project at all, a service directory holding
  none, a project no restore reached, and a restore's record or a project
  file it cannot read. A `src/Services/` with `.gitkeep` and nothing else was
  emptied on purpose and passes
  ([ADR-447](../../docs/backend-architecture/adr/ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)).

## What it leaves alone

- The hosts outside `src/Services/` and the building blocks, which have no
  row in the table.
- A `<Reference>` to an assembly file, which a restore does not record. The
  emitted gates see it once code uses it.

## How it runs

The suite runs in the `pipeline-gate` job of
[`ci.yml`](../workflows/ci.yml), since it builds every tree it judges and
needs no restore. The gate itself runs there in `build`, behind the restore
of the solution, in `scaffold-build`, over the services `tools/new-service`
has just rendered, and in `removal-build`, over what `tools/remove-service`
left. Locally, behind a restore:

```bash
dotnet restore Platform.slnx
py -3.14 .github/declared-reference-gate/declared_reference_gate.py
```
