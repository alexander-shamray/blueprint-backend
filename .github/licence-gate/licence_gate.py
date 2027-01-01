#!/usr/bin/env python3
"""Fail the build on a package pin whose licence has not been cleared (Section 4.4).

The README's *What it reads* names every file read, and why.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ElementTree
from collections import Counter
from pathlib import Path

GATE_DIR = Path(__file__).resolve().parent
REPO_ROOT = GATE_DIR.parents[1]

DEFAULT_PINS = REPO_ROOT / "Directory.Packages.props"
DEFAULT_REGISTER = REPO_ROOT / "docs" / "backend-architecture" / "appendix-b-licences.md"
DEFAULT_ALLOWED = GATE_DIR / "allowed-licences.txt"
DEFAULT_CHAPTERS = REPO_ROOT / "docs" / "backend-architecture"

# The register's tables this gate reads. The others record what was avoided and
# what still needs review, and a pin matching either of those has no business
# being in the props file to begin with.
CHOSEN_HEADING = "## Chosen — free for commercial use"
KEPT_OUT_HEADING = "## Kept out of the images"
SHIPPED_HEADING = "## Shipped under terms cleared by package"

# Section 4.4 names the classes of register row that will never carry a pin, and
# each that holds a package identity in the Chosen table is encoded below.
# Infrastructure products carry no identity, so they never enter this check.

# Rows skipped whole. Both Aspire rows are deliberately unpinned (Section 4.4,
# Section 14.2): their licences are cleared ahead of a decision not yet taken.
UNPINNED_ROWS = frozenset({"Aspire.Hosting.*", "Aspire.*"})

# Identities cleared as the unchosen half of an either/or row. Clearing a
# licence for an alternative is not a commitment to restore it.
UNPINNED_ALTERNATIVES = frozenset({"AwesomeAssertions"})

# The register writes licences the way prose does; the allow-list writes SPDX.
# One spelling map, applied in one direction. An unmapped spelling falls through
# unchanged and is then reported as a spelling this gate cannot name, which is
# the safe direction: a licence it cannot name is a licence it must not clear.
SPDX = {
    "MIT": "MIT",
    "Apache 2.0": "Apache-2.0",
    "BSD-3": "BSD-3-Clause",
    "MPL 2.0": "MPL-2.0",
}

# What the map above can produce. A part that is neither a spelling the map
# knows nor an identifier it emits is one this gate has no name for, and naming
# a licence is the whole of what it does before deciding about it.
NAMEABLE = frozenset(SPDX.values())

# Element names that add a package to what CI restores. `GlobalPackageReference`
# is the one worth naming: it shares nothing but a file with `PackageVersion`
# and injects its package into every project in the repository.
PIN_ELEMENTS = frozenset({"PackageVersion", "GlobalPackageReference"})
PIN_NAMES = frozenset(name.lower() for name in PIN_ELEMENTS)

# Directories the project scan does not descend into. `obj` is the load-bearing
# one — a restore writes generated MSBuild files there, so a scan that read them
# would be reading the restore it exists to check. Each declines only what git
# does not track: a committed file under one is imported like any other.
SKIPPED_DIRECTORIES = frozenset({"obj", "bin", ".git"})

# `/branch` forks each PR's worktree here: another branch's checkout, whose
# projects answer to that branch's pins and not to this one's.
SKIPPED_ROOT_PATH = (".claude", "worktrees")

# What a restore reads: a `PackageReference` carrying a `Version` is legal in a
# props or targets file too, and reaches every project at once. The props file is
# not excluded, so a stray `PackageReference` or `PackageDownload` there is caught.
PROJECT_SUFFIXES = (".csproj", ".props", ".targets")

# The asset groups of a restore whose files a publish copies. A package holding
# only `compile` or `build` assets puts no file of its own in an image.
PUBLISHED_GROUPS = ("runtime", "native", "runtimeTargets", "resource", "contentFiles")

# A Dockerfile's publish command, up to the operator that ends it.
PUBLISH_COMMAND = re.compile(r"\bdotnet\s+publish\b([^\n;&|]*)")
PUBLISH_PROPERTY = re.compile(r"(?:^|\s)(?:-|--|/)(?:p|property):(\S+)")

# Publish properties that no package reference is conditioned on. Any other one
# can change the graph, so its project is restored again with it.
RESTORE_NEUTRAL = frozenset({"useapphost"})

# An MSBuild tag, and the two attributes that make a pin of it read one tag at
# a time rather than as one ordered pattern. Either attribute may be written
# first and either quote character is legal, so a pattern fixing the order and
# the quotes reads one spelling of the pair and passes the rest of them.
TAG = re.compile(r"<[A-Za-z][^<>]*>")
PIN_ATTRIBUTE = re.compile(r"""\b(Include|Version)\s*=\s*(?:"([^"]*)"|'([^']*)')""")


def local_name(element: ElementTree.Element) -> str:
    """An element's name with any XML namespace stripped.

    `root.iter("PackageVersion")` matches nothing the moment an `xmlns` is
    declared on `<Project>`, because ElementTree spells a namespaced tag
    `{uri}PackageVersion`. MSBuild accepts both spellings and restores the same
    packages either way, so a gate reading only one of them is a gate an
    attribute switches off silently.
    """
    tag = element.tag
    if not isinstance(tag, str):
        return ""
    return tag.rsplit("}", 1)[-1]


def parse_msbuild(path: Path) -> ElementTree.Element:
    """The root element of an MSBuild document or a nuspec, with a DTD refused outright.

    Entity expansion and quadratic blowup both need a DTD, and neither file has
    a use for one. Refusing it is cheaper than a defusedxml dependency.
    """
    text = path.read_text(encoding="utf-8-sig")
    if "<!DOCTYPE" in text or "<!ENTITY" in text:
        raise ValueError(f"{path} declares a DTD, which no file this gate reads has a reason to")

    return ElementTree.fromstring(text)


def read_pins(path: Path) -> set[str]:
    """Every package identity pinned in Directory.Packages.props.

    Both element names that pin one, rather than the obvious one.
    `GlobalPackageReference` shares nothing but a file with `PackageVersion`,
    needs no row beside it, and reaches further than any single project: it
    injects its package into all of them.
    """
    root = parse_msbuild(path)
    pins = set()

    for element in root.iter():
        if local_name(element).lower() not in PIN_NAMES:
            continue

        # `Include` is how central management names a package, and it is the
        # only identity this gate reads. An element without one is refused
        # rather than skipped: `Update` sets a version on an item defined
        # elsewhere, so passing over it would restore a package no register row
        # was asked about.
        identity = element.attrib.get("Include")

        if identity is None:
            attributes = ", ".join(sorted(element.attrib)) or "none"
            raise ValueError(
                f"{path}: <{local_name(element)}> has no Include attribute "
                f"(it carries {attributes}). This gate reads Include and nothing "
                f"else, so it can say neither whether this element pins a package "
                f"nor which one — `Remove` pins nothing and a declaration inside "
                f"an ItemDefinitionGroup carries no attributes at all, and this "
                f"refusal cannot tell either of those from a pin it cannot read.")

        pins.add(identity)

    return pins


def find_projects(root: Path) -> list[Path]:
    """Every MSBuild file the scan below will read, in path order.

    Separate from the scan so its reach can be checked on its own: a glob that
    matched nothing would report no fault in a set it never read. Every suffix
    in `PROJECT_SUFFIXES` is walked, not `.csproj` alone, because a props or
    targets file reaches every project that imports it.
    """
    tracked = tracked_files(root)
    projects: list[Path] = []
    for suffix in PROJECT_SUFFIXES:
        for path in root.rglob(f"*{suffix}"):
            parts = path.relative_to(root).parts
            skipped = (SKIPPED_DIRECTORIES.intersection(parts[:-1])
                       or parts[:len(SKIPPED_ROOT_PATH)] == SKIPPED_ROOT_PATH)
            if skipped and path not in tracked:
                continue
            projects.append(path)
    return sorted(projects)


def tracked_files(root: Path) -> set[Path]:
    """Every path git's index holds under `root`, or none when `root` is no checkout.

    A checkout whose index cannot be read raises rather than returning none, so
    the gate fails instead of reading less than it claims.
    """
    if not (root / ".git").exists():
        return set()
    listed = subprocess.run(
        ["git", "-C", str(root), "ls-files", "-z", "--cached"],
        capture_output=True,
        check=True).stdout
    return {root / os.fsdecode(name) for name in listed.split(b"\0") if name}


def scan_projects(root: Path, pins_file: Path | None = None) -> list[str]:
    """Every project-level spelling that restores what the pins do not name (README, *What it reads*).

    Parsed rather than grepped, and an empty subject is a finding: a glob that
    matched nothing reports what a repository with no fault reports.
    """
    projects = find_projects(root)
    if not projects:
        # Output stays ASCII, for the reason main() gives at the other end.
        return [f"{root} holds no MSBuild project file, so the project scan read "
                f"nothing, "
                f"which is not the same result as a scan that found nothing"]

    pins_path = (pins_file or root / "Directory.Packages.props").resolve()
    pins_name = pins_path.relative_to(root.resolve()).as_posix() if pins_path.is_relative_to(root.resolve()) \
        else str(pins_path)

    findings: list[str] = []
    for project in projects:
        name = project.relative_to(root).as_posix()
        for element in parse_msbuild(project).iter():
            tag = local_name(element)
            # NuGet restores a pin from any imported file and read_pins reads one, and a
            # PackageDownload names its own version wherever it is (README, What it refuses).
            if tag.lower() in PIN_NAMES and project.resolve() != pins_path:
                identity = element.attrib.get("Include", element.attrib.get("Update", "?"))
                findings.append(
                    f"{name}: {tag} {identity} pins a package outside {pins_name}, "
                    f"which this gate reads alone, so it restores a package no register "
                    f"row was asked about")
            elif tag.lower() == "packagedownload":
                identity = element.attrib.get("Include", element.attrib.get("Update", "?"))
                findings.append(
                    f"{name}: {tag} {identity} restores a version of its own, "
                    f"which no pin declares and no register row was asked about")
            elif tag.lower() == "packagereference":
                identity = element.attrib.get("Include", element.attrib.get("Update", "?"))
                # Item metadata is a name MSBuild reads without regard to case,
                # as an attribute or as a child element alike.
                for metadata in ("Version", "VersionOverride"):
                    if any(key.lower() == metadata.lower() for key in element.attrib):
                        findings.append(
                            f"{name}: PackageReference {identity} carries a {metadata} "
                            f"attribute, so it restores a version no pin declares")
                    if any(local_name(child).lower() == metadata.lower() for child in element):
                        findings.append(
                            f"{name}: PackageReference {identity} carries a {metadata} child "
                            f"element, so it restores a version no pin declares")
            elif tag.lower() == "managepackageversionscentrally":
                value = (element.text or "").strip()
                if value.lower() != "true":
                    findings.append(
                        f"{name}: sets ManagePackageVersionsCentrally to '{value}', which "
                        f"puts the project outside Directory.Packages.props and outside "
                        f"this gate")

    return findings


def read_register(path: Path, heading: str = CHOSEN_HEADING) -> list[tuple[list[str], str]]:
    """The table under `heading` as (identities, licence cell) pairs, in file order."""
    rows: list[tuple[list[str], str]] = []
    in_section = False

    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith("## "):
            in_section = line.strip() == heading
            continue
        if not in_section or not line.startswith("|"):
            continue

        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        if len(cells) < 2 or cells[0] == "Package":
            continue
        if set(cells[0]) <= {"-", ":"}:
            continue

        rows.append((re.findall(r"`([^`]+)`", cells[0]), cells[1]))

    return rows


def chapter_pins(chapters: Path) -> list[str]:
    """Package versions printed in the blueprint rather than cited from the file.

    docs/change-locality.md section 2 gives a version one owner and names
    Appendix B as the single exception, so that file is passed over and every
    other is read. The shape is MSBuild's attribute pair, taken from one tag
    at a time so that neither the order of the two attributes nor the quote
    character around them decides whether the pair is seen; a version named in
    prose, as Appendix B names one, is a different claim and not this gate's.
    """
    findings = []
    for path in sorted(chapters.rglob("*.md")):
        if path.name == "appendix-b-licences.md":
            continue
        for tag in TAG.findall(path.read_text(encoding="utf-8")):
            attributes: dict[str, str] = {}
            for name, double_quoted, single_quoted in PIN_ATTRIBUTE.findall(tag):
                attributes.setdefault(name, double_quoted or single_quoted)
            if "Include" in attributes and "Version" in attributes:
                findings.append(
                    f"{path.name} prints a pin: {attributes['Include']} {attributes['Version']}. "
                    f"Directory.Packages.props owns the version; cite the file instead")
    return findings


def read_allowed(path: Path) -> set[str]:
    """The allow-list, one SPDX identifier per line.

    The stripped line is computed once and both decisions are taken on it, so
    an indented comment cannot become an entry.
    """
    allowed: set[str] = set()
    for line in path.read_text(encoding="utf-8").splitlines():
        stripped = line.strip()
        if stripped and not stripped.startswith("#"):
            allowed.add(stripped)
    return allowed


def spdx(licence_cell: str) -> list[str]:
    """Split a register licence cell into SPDX identifiers.

    Every part it returns has to be allowed, because this function is where the
    ambiguity is: a `/` in a register cell is a disjunction to a reader and this
    gate cannot tell one from a conjunction. A spelling the map cannot name
    falls through unchanged, so `audit` can report it as unnamed rather than as
    forbidden — two different failures with two different repairs.
    """
    parts = [part.strip() for part in licence_cell.split("/")]
    return [SPDX.get(part, part) for part in parts if part]


def published_projects(root: Path) -> tuple[list[tuple[str, tuple[str, ...]]], list[str]]:
    """Each project the Dockerfiles publish with the properties that can move its graph, and what was unreadable.

    The Dockerfiles and not a list of hosts, so a new image is covered the day
    it can be built.
    """
    published: set[tuple[str, tuple[str, ...]]] = set()
    findings: list[str] = []
    for path in sorted(tracked_files(root) or root.rglob("*")):
        lowered = path.name.lower()
        # The scaffold's template is published by the service rendered from it, whose own Dockerfile is read.
        if "dockerfile" not in lowered or lowered.endswith((".dockerignore", ".tmpl")) or not path.is_file():
            continue
        lines = [line for line in path.read_text(encoding="utf-8").splitlines()
                 if not line.lstrip().startswith("#")]
        text = re.sub(r"\\[ \t]*\n", " ", "\n".join(lines))
        for arguments in PUBLISH_COMMAND.findall(text):
            projects = re.findall(r"[^\s\"']+\.csproj\b", arguments)
            properties = tuple(sorted(value for value in PUBLISH_PROPERTY.findall(arguments)
                                      if value.partition("=")[0].lower() not in RESTORE_NEUTRAL))
            if len(projects) != 1:
                findings.append(
                    f"{path.relative_to(root).as_posix()}: a dotnet publish naming "
                    f"{len(projects)} project files, so this gate cannot say what its image holds")
                continue
            published.add((projects[0], properties))
    if not published and not findings:
        findings.append(f"{root} holds no Dockerfile that publishes a project, so the published "
                        f"check read nothing")
    return sorted(published), findings


def restore_as_published(root: Path, project: str, properties: tuple[str, ...], artifacts: Path) -> None:
    """Restore one project with its image's own properties, apart from the solution's restore."""
    subprocess.run(
        [
            "dotnet",
            "restore",
            str(root / project),
            f"-p:ArtifactsPath={artifacts}",
            *(f"-p:{value}" for value in properties)],
        check=True,
        stdout=subprocess.DEVNULL)


def declared_licence(package: Path) -> str:
    """What a restored package's nuspec declares, in the spelling its register row takes.

    An SPDX expression or an address as it stands, and a licence file as the
    hash of its text. Empty when the package declares none.
    """
    nuspecs = sorted(package.glob("*.nuspec"))
    if len(nuspecs) != 1:
        return ""
    found = {local_name(element): element for element in parse_msbuild(nuspecs[0]).iter()
             if local_name(element) in ("license", "licenseUrl")}
    licence = found.get("license")
    if licence is None:
        url = found.get("licenseUrl")
        return "" if url is None else (url.text or "").strip()
    value = (licence.text or "").strip()
    if licence.attrib.get("type") != "file":
        return value
    terms = package / value.replace("\\", "/")
    return f"sha256:{hashlib.sha256(terms.read_bytes()).hexdigest()}" if terms.is_file() else ""


def expression_allowed(expression: str, allowed: set[str]) -> bool:
    """Whether an SPDX expression can be met by allowed licences alone.

    Unlike a register cell's `/`, SPDX's `OR` is a choice and says so. An
    expression with parentheses or an exception is not read, so it needs a row.
    """
    if "(" in expression:
        return False
    return any(all(part.strip() in allowed for part in choice.split(" AND "))
               for choice in expression.split(" OR "))


def audit_published(
    root: Path,
    artifacts: Path,
    register: Path,
    allowed: set[str],
    restore=restore_as_published
) -> tuple[list[str], int]:
    """Every published package nobody cleared, transitive ones included, and how many were read."""
    published, findings = published_projects(root)
    holders: dict[tuple[str, str], tuple[Path | None, set[str]]] = {}
    for project, properties in published:
        name = Path(project).stem
        output = artifacts
        if properties:
            output = artifacts / "published" / re.sub(r"[^\w.=-]", "_", " ".join((name, *properties)))
            restore(root, project, properties, output)
        path = output / "obj" / name / "project.assets.json"
        if not path.is_file():
            findings.append(f"{name} is published by an image and {path.name} is not under "
                            f"{output.name}/obj/{name}/: restore the solution first")
            continue
        assets = json.loads(path.read_text(encoding="utf-8"))
        for target in assets["targets"].values():
            for key, library in target.items():
                files = [file for group in PUBLISHED_GROUPS for file in library.get(group, {})]
                if library.get("type") != "package" or all(file.endswith("_._") for file in files):
                    continue
                relative = assets["libraries"][key]["path"]
                folder = next(
                    (Path(base) / relative for base in assets["packageFolders"]
                     if (Path(base) / relative).is_dir()),
                    None)
                identity, version = key.split("/", 1)
                holders.setdefault((identity, version), (folder, set()))[1].add(name)

    kept_out = {identity.lower() for identities, _ in read_register(register, KEPT_OUT_HEADING)
                for identity in identities}
    cleared = {identity.lower(): (identity, re.findall(r"`([^`]+)`", cell))
               for identities, cell in read_register(register, SHIPPED_HEADING)
               for identity in identities}
    used: set[str] = set()

    for (identity, version), (folder, projects) in sorted(holders.items()):
        where = f"{identity} {version}, published by {', '.join(sorted(projects))},"
        if identity.lower() in kept_out:
            findings.append(
                f"{where} is registered as kept out of the images: the project needs the direct "
                f"reference with ExcludeAssets=\"all\" that Directory.Build.props gives a host by name")
            continue
        declared = declared_licence(folder) if folder else ""
        if not declared:
            findings.append(f"{where} declares no licence this gate can read")
            continue
        if expression_allowed(declared, allowed):
            continue
        row = cleared.get(identity.lower())
        used.add(identity.lower())
        if row is None:
            findings.append(f"{where} declares {declared}, which is outside the allow-list, and no row "
                            f"under '{SHIPPED_HEADING[3:]}' in Appendix B clears it")
        elif row[1] != [declared]:
            findings.append(f"{where} declares {declared}, and its Appendix B row clears "
                            f"{', '.join(row[1]) or 'nothing'}: read the terms again")

    for key in sorted(cleared.keys() - used):
        findings.append(f"{cleared[key][0]} has a row under '{SHIPPED_HEADING[3:]}' in Appendix B that no "
                        f"published package needs: remove it")
    return findings, len(holders)


def audit(
    pins: set[str],
    rows: list[tuple[list[str], str]],
    allowed: set[str],
    kept_out: frozenset[str] = frozenset()
) -> list[str]:
    """Every disagreement between the pins and the register, worst first.

    What each refusal means is the README's (*What it refuses*). A pin in
    `kept_out` is not judged by licence; `audit_published` holds it out.
    """
    registered: dict[str, list[str]] = {}
    holding: Counter[str] = Counter()
    for identities, licence_cell in rows:
        if UNPINNED_ROWS.intersection(identities):
            continue
        holding.update(set(identities))
        for identity in identities:
            registered[identity] = spdx(licence_cell)
    repeated = [f"{identity} is registered by {count} rows of Appendix B, and only the last one's licence would "
                f"be judged: leave it one row" for identity, count in sorted(holding.items()) if count > 1]

    unregistered: list[str] = []
    forbidden: list[str] = []
    for pin in sorted(pins - kept_out):
        licences = registered.get(pin)
        if licences is None:
            unregistered.append(
                f"{pin} is pinned and absent from Appendix B: its licence has never been cleared")
            continue
        # An empty cell, or one of slashes alone, names nothing; read as no parts, it would clear itself.
        if not licences:
            forbidden.append(
                f"{pin} is registered with no licence in its Appendix B row: a licence "
                f"this gate cannot name is one it must not clear")
            continue
        unnamed = [licence for licence in licences if licence not in NAMEABLE]
        if unnamed:
            forbidden.append(
                f"{pin} is registered as {' / '.join(licences)}, and "
                f"{' / '.join(unnamed)} is not a licence spelling this gate knows. "
                f"Two faults reach this line and they are repaired in different "
                f"files: a misspelt register cell is fixed in Appendix B, and a "
                f"real spelling nobody has taught this gate is added to SPDX in "
                f"licence_gate.py. Naming a licence is not clearing it — a newly "
                f"nameable one still needs a line in allowed-licences.txt, which "
                f"is a decision rather than a transcription")
            continue
        refused = [licence for licence in licences if licence not in allowed]
        if refused:
            forbidden.append(
                f"{pin} is registered as {' / '.join(licences)}, which puts "
                f"{' / '.join(refused)} outside the allow-list")

    stale: list[str] = []
    for identity in sorted(registered.keys() | kept_out):
        if identity in pins or identity in UNPINNED_ALTERNATIVES:
            continue
        stale.append(
            f"{identity} is registered in Appendix B and pinned nowhere: a dropped pin, "
            f"or a row that outlived its dependency")

    return unregistered + forbidden + repeated + stale


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pins", type=Path, default=DEFAULT_PINS)
    parser.add_argument("--register", type=Path, default=DEFAULT_REGISTER)
    parser.add_argument("--allowed", type=Path, default=DEFAULT_ALLOWED)
    parser.add_argument("--chapters", type=Path, default=DEFAULT_CHAPTERS)
    parser.add_argument("--projects", type=Path, default=REPO_ROOT)
    parser.add_argument(
        "--published",
        action="store_true",
        help="also read every package the images publish, which needs a restore first")
    args = parser.parse_args(argv)

    pins = read_pins(args.pins)
    rows = read_register(args.register)
    projects = find_projects(args.projects)
    allowed = read_allowed(args.allowed)
    kept_out = frozenset(identity for identities, _ in read_register(args.register, KEPT_OUT_HEADING)
                         for identity in identities)
    findings = audit(pins, rows, allowed, kept_out)
    findings += chapter_pins(args.chapters)
    findings += scan_projects(args.projects, args.pins)
    published = 0
    if args.published:
        uncleared, published = audit_published(args.projects, args.projects / "artifacts", args.register, allowed)
        findings += uncleared

    if findings:
        print(f"Licence gate: {len(findings)} finding(s) across {len(pins)} pinned package(s) "
              f"and {len(projects)} project(s).\n")
        for finding in findings:
            print(f"  {finding}")
        print(f"\nReconcile {args.pins.name} and {args.register.name} in the same"
              f" change. A project naming a version of its own is reconciled the other"
              f" way: move the pin into {args.pins.name} and register it; a PackageDownload,"
              f" which no pin can declare, is removed. A chapter"
              f" printing one loses the version and cites the file.")
        return 1

    # Output stays ASCII. A gate whose job is to report a failure must not be the
    # thing that fails, and stdout encoding on a runner is not ours to assume.
    print(f"Licence gate: {len(pins)} pinned package(s). Every one registered and "
          f"licence-cleared, or kept out of the images. {len(projects)} MSBuild file(s) pin nothing of their own, "
          f"and no chapter writes a version the file owns as an MSBuild "
          f"Include/Version pair.")
    if args.published:
        print(f"{published} published package(s), transitive ones included, every one licence-cleared.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
