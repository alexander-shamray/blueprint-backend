# The licence gate

**The claim: every package `Directory.Packages.props` pins has a licence
somebody cleared or is pinned to be kept out of the images, every package an
image publishes is licence-cleared, brought by another or not, no project steps
past the pins file by the `PackageReference`, pin-element and
central-management forms listed below, and no chapter writes a version the file
owns as an MSBuild `Include`/`Version` pair.**
[§4.4](../../docs/backend-architecture/04-solution-structure.md) states the
rule; this file owns what the gate reads to enforce it, what it refuses, and
where its claim stops — which is narrower than "no package reaches a restore
uncleared", for the reason under *What it does not claim*.

## What it reads

- `Directory.Packages.props` — the pins, `PackageVersion` and
  `GlobalPackageReference` alike, read from this file and no other.
- [Appendix B](../../docs/backend-architecture/appendix-b-licences.md) — the
  register of what is cleared, matched on the backticked package identities
  its rows carry, never on the product a package is named after.
- `allowed-licences.txt` beside this file — the licences the register may
  name.
- Every `.csproj`, `.props` and `.targets` outside the directories
  `SKIPPED_DIRECTORIES` in `licence_gate.py` names and outside
  `.claude/worktrees/`, where `/branch`'s worktrees hold other branches'
  checkouts, and every one git's index holds even inside them, since a
  committed file is imported wherever it sits, the props file included,
  for the ways a
  project steps past central pinning: a `PackageReference` naming its own
  version — a `Version` attribute, a `Version` child element or a
  `VersionOverride` — a `PackageVersion` or `GlobalPackageReference` in any
  file but the props file, a `PackageDownload` in any file, and
  `ManagePackageVersionsCentrally` set to anything but `true`. A shared
  `.props` does any of these for every project that imports it — every
  project, for `Directory.Build.props` — which is why the scan reaches past
  the projects.
- Every chapter and appendix under `docs/backend-architecture/`, for an
  MSBuild `Include`/`Version` pair — a pin printed into the blueprint.
  [`docs/change-locality.md`](../../docs/change-locality.md) §2 gives a
  version one owner and names Appendix B as the single exception, so that
  file is passed over and every other is read. A version named in prose, as
  Appendix B names one, is a different claim and not this gate's.

With `--published` it also reads what the images hold, for which the solution
is restored first:

- every tracked Dockerfile, for the projects its `dotnet publish` commands
  name;
- each such project's `project.assets.json` under `artifacts/obj/`, for the
  packages whose files a publish copies, transitive ones included. A publish
  that passes a property a package reference may be conditioned on is restored
  again with it, under `artifacts/published/`, since the solution's restore
  resolved another graph;
- each of those packages' nuspec, for the licence it declares: an SPDX
  expression, a licence file or an address.

Everything else it reads is text, so nothing needs restoring first, and that is
what lets [§15.1](../../docs/backend-architecture/15-cicd-deployment.md) keep
it off the build's path: it runs beside the build, never downstream of it.

## What it refuses

- a pin the register does not name;
- a registered identity pinned nowhere — a dropped pin, or a row that
  outlived its dependency. §4.4's carve-outs are encoded as exceptions to this
  one: the Aspire rows are deliberately unpinned, and an either/or row
  expects only its chosen half;
- a project that pins for itself rather than through the props file,
  including a pin element written in another file, a file the props file
  imports among them, since the pins are read from that one alone, and a
  `PackageDownload` anywhere, since it names its own version and no pin can
  declare one;
- a package two rows register, since the gate judges one licence cell for each
  and the other would clear unread;
- a pinned package whose register row's licence cell names nothing, empty
  or slashes alone: a cell read as no licences would otherwise clear itself;
- a pinned package whose register row names a licence any part of which is
  outside `allowed-licences.txt`, unless the row is under *Kept out of the
  images*, whose licence is not judged since nothing may ship it.
  **Every** part of a multi-part cell has to be inside it: the gate reads a
  `/` and cannot tell a disjunction from a conjunction, so a row cleared
  because one half was allowed would clear the other with it. So where a
  package really is offered under either licence, its row names the one
  taken here;
- a licence whose spelling its map does not know. That is a separate finding
  from the one above because it has a separate repair — a misspelt cell is
  fixed in the register, a spelling nobody has taught the gate in
  `licence_gate.py` — and teaching it is not clearing it, since a newly
  nameable licence still needs an allow-list line. The vocabulary is closed
  on purpose, so a real identifier the map has never been shown is refused
  too;
- with `--published`, a published package that declares anything but an
  expression the allow-list meets, unless its row under *Shipped under terms
  cleared by package* in Appendix B quotes the same declaration. A licence file
  is quoted by its hash, so terms that change with a version are read again.
  An SPDX `OR` is a choice, unlike a register cell's `/`; an expression with
  parentheses or an exception is not read, and needs a row;
- with `--published`, a package under *Kept out of the images* whose files a
  project publishes; a row under the other heading that nothing needs; a
  published project no restore has reached; and a tree whose Dockerfiles
  publish nothing, or a publish whose project it cannot name;
- no MSBuild project file found at all, because a scan that matched nothing
  reports exactly what a repository with no fault reports.

## What it does not claim

- **The licence of an Aspire row.** The three licence-cell refusals above
  are made per pin, and the deliberately unpinned Aspire rows are skipped
  whole, so an empty, forbidden or unknown licence there passes. A pin of an
  Aspire package is refused as unregistered, since the rows name globs, so
  the cell is read only once a row names the package and leaves
  `UNPINNED_ROWS`.
- **What a base image holds**, or a file a package's own build targets copy.
  The published check reads the packages a restore resolves and the files their
  asset groups name. It reads slightly more than is published, too: a
  `PrivateAssets="all"` reference is judged although a publish leaves it out.
- **The text behind an address.** A nuspec that names a licence by address is
  held to that address, and what it serves can change.
- **Whether a version is current or safe.** It asks where a `Version` is
  written and nothing else about it, so currency and vulnerability scanning
  are a separate obligation and nothing here meets it.
- **A pin printed in prose.** The chapter check reads MSBuild's attribute
  pair, which is what a transcription of the props file looks like. A
  sentence naming a version in words passes, and the reviewer carries it.
- **A tool the manifest pins.** `.config/dotnet-tools.json` is not read, so
  a package `dotnet tool restore` resolves passes uncleared; Appendix B
  carries each such tool in prose, and the reviewer checks the two agree.

## How it runs

The `licence-gate` job in [`ci.yml`](../workflows/ci.yml) tests it and then
runs it, after the secret scan and beside the build. The
`published-licences` job restores the solution and runs it with `--published`,
and `publish-images` waits for that job, so no image is pushed uncleared.
