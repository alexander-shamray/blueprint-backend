# The rename-product tool

An adopter keeps the building blocks, the gates, the Compose baseline and the library chart
([ADR-062](../../docs/backend-architecture/adr/ADR-062-the-domain-is-a-reference-implementation.md)), and all of them
carry this product's name. One command gives a fresh clone another
([ADR-445](../../docs/backend-architecture/adr/ADR-445-a-clone-is-renamed-by-one-command-and-a-list-says-what-keeps-the-old-name-3033.md)):

```bash
python tools/rename-product/rename_product.py rename Acme --prefix Contoso
python tools/rename-product/rename_product.py check
```

| Argument | |
|---|---|
| `product` | One PascalCase word. It takes the place of "commerce" in each case it is written in |
| `--prefix` | One PascalCase word for the packages, the product when left out. It takes the place of "Blueprint" |
| `--dry-run` | Work the rename out, check it, and write nothing |

`check` reads the tree as it is and fails on any old name outside the list below. `rename` makes the same check on what
it is about to write, and writes nothing when a use would be left.

## What is the name

**"commerce" is the product**: the Keycloak realm and the API audience, the Helm library chart and its templates, the
Compose project and so its containers and volumes, the `Commerce.*` meters and trace sources, the cluster's namespace,
the broker's `20-commerce.conf`.

**"Blueprint" is the prefix wherever it names a thing somebody runs or installs**: the package ids, the
`BLUEPRINT_REGISTRY` and `BLUEPRINT_TAG` variables, the `blueprint.local` registry default, the `blueprint://` redirect
of the mobile app, the Java package and Maven group of the phone sign-in, the throwaway cluster. Each has a rule in
`PREFIX_FORMS`, so a new kind of use fails until it has one.

**It is not the name where it means the specification or a repository.** These forms stay wherever they stand:

- "the blueprint", the documents under `docs/backend-architecture/`. Markdown may use the word on its own; anywhere else
  a bare word could be a setting, so it has to be that phrase, "blueprint tree", "blueprint files" or the `BLUEPRINT`
  constant a gate keeps their path in;
- `blueprint-backend`, `blueprint-frontend`, `blueprint-admin` and `blueprint-harness`, and every link to them;
- the `validate-blueprint` command, which audits the specification;
- "e-commerce", the word;
- the file name of an ADR or of a document under `docs/superpowers/`, because those files do not move.

## The places that keep the old name

| Place | Why |
|---|---|
| `.harness/` | The harness's own |
| `docs/backend-architecture/adr/` | A record is never rewritten |
| `docs/backend-architecture/appendix-a-adrs.md` | It repeats the records' titles |
| `docs/lessons.md` | A closed record |
| `docs/pr-decision-log.md` | A closed record |
| `docs/superpowers/` | A frozen record |
| `tools/quality-sets/reviews.json` | Reviews quoted as they were written |
| `tools/quality-sets/sweeps.json` | Findings quoted as they were written |
| `tools/rename-product/` | This tool, which has to spell what it looks for |

Every file `.harness/manifest.json` lists is added to them: the harness's drift gate refuses an edit to one.

## What it refuses

A refusal writes nothing.

- A name that is not one PascalCase word of 2 to 20 letters and digits. It has to serve as a Java package, a variable,
  a URL scheme and a host name at once.
- A name that holds either old one, is a reserved word of Java, or is the first word of a project in `Platform.slnx`.
- A tree with uncommitted changes, so that the rename is one diff to read and one to undo.
- A clone already renamed.

## What is left to you

- **What lives outside the clone**: the mobile and web apps' realm, audience and redirect, the registry, the DNS names,
  and a realm or a volume that already exists under the old name, which nothing here migrates.
- **The example addresses.** `id.example.com` and the like are placeholders with or without this name.
- **This directory and CI's `rename-build` job.** Delete both in the rename's own pull request, once `check` has passed:
  the job renames a tree, and is refused one that has been. With them go the step of the `scaffold` job that runs
  this suite, one from the count in `test_pipeline_gate.py`'s `test_the_real_workflow_has_every_stage_in_view`, and the
  mentions of either in `.github/pipeline-gate/README.md` and in `docs/`, the ADRs aside.

## The suite

```bash
cd tools/rename-product && py -3.14 -m unittest
```

It works the rename out over this repository, so it fails on a new use of either name that no rule covers. It reads text
only. CI's `rename-build` job renames a checkout, builds it and runs its tests.
