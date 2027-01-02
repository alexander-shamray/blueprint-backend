#!/usr/bin/env python3
"""Fail the build on a reference a service project declares and Section 4.2's table does not allow.

The README beside it owns what this reads, what it refuses and what it leaves alone. Stdlib only.
"""
from __future__ import annotations

import argparse
import json
import posixpath
import sys
import xml.etree.ElementTree as ElementTree
from dataclasses import dataclass
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
SERVICES = "src/Services"
BLOCKS = "src/BuildingBlocks"

# Named, as the emitted gates name them: a test library shares the prefix, and no service hosts the assistant (ADR-149).
SERVICE_BLOCKS = (
    "Common.Application",
    "Common.Contracts",
    "Common.Domain",
    "Common.Infrastructure",
    "Common.Infrastructure.Messaging",
    "Common.Web")

BASE_FRAMEWORK = frozenset({"Microsoft.NETCore.App"})


@dataclass(frozen=True)
class Row:
    """One row of the table; `None` is a row that says any package, or any shared framework."""

    layers: tuple[str, ...]
    blocks: tuple[str, ...]
    packages: frozenset[str] | None = None
    frameworks: frozenset[str] | None = None


HOST = Row(layers=("Application", "Infrastructure"), blocks=SERVICE_BLOCKS)

ROWS = {
    # The analyser of Directory.Build.props' "Domain analysis" runs in the compiler and reaches no assembly.
    "Domain": Row(
        layers=(),
        blocks=("Common.Domain",),
        packages=frozenset({"Microsoft.CodeAnalysis.BannedApiAnalyzers"}),
        frameworks=BASE_FRAMEWORK),
    "Application": Row(
        layers=("Domain",),
        blocks=("Common.Application", "Common.Contracts"),
        packages=frozenset({
            "Dapper",
            "FluentValidation",
            "FluentValidation.DependencyInjectionExtensions",
            "Microsoft.Extensions.Logging.Abstractions",
            "Microsoft.Extensions.Options"
        }),
        frameworks=BASE_FRAMEWORK),
    "Infrastructure": Row(layers=("Domain", "Application"), blocks=SERVICE_BLOCKS),
    # NativeInterop is declared to keep its files out of the image (Directory.Build.props, "Kept out of the images").
    "Migrator": Row(
        layers=("Infrastructure",),
        blocks=(),
        packages=frozenset({
            "Microsoft.EntityFrameworkCore.Design",
            "Microsoft.Extensions.Hosting",
            "Microsoft.Identity.Client.NativeInterop"
        }),
        frameworks=BASE_FRAMEWORK),
    "Api": HOST,
    "Worker": HOST
}


class Unreadable(Exception):
    """A project whose declared references could not be read, which is never a project that declares none."""


@dataclass(frozen=True)
class Declared:
    projects: frozenset[str]
    packages: frozenset[str]
    frameworks: frozenset[str]


def service_project(service: str, layer: str) -> str:
    return f"{SERVICES}/{service}/{service}.{layer}/{service}.{layer}.csproj"


def block_project(block: str) -> str:
    return f"{BLOCKS}/{block}/{block}.csproj"


def find_projects(root: Path) -> list[str]:
    """Every project file under the services, of any language, by its path from the root."""
    return sorted(path.relative_to(root).as_posix() for path in (root / SERVICES).rglob("*.*proj") if path.is_file())


def layer_of(project: str) -> str | None:
    """The row a project answers to, or None where its path is not the one Section 4.1 gives a service's project."""
    service = project.split("/")[2]
    return next((layer for layer in ROWS if project == service_project(service, layer)), None)


def folded(names: frozenset[str] | set[str]) -> set[str]:
    """Names as NuGet and a Windows checkout compare them, without regard to case."""
    return {name.casefold() for name in names}


def read_assets(root: Path, project: str) -> Declared:
    """What a restore recorded as the project's own references, imported props included."""
    name = Path(project).stem
    file = f"artifacts/obj/{name}/project.assets.json"
    try:
        spec = json.loads((root / file).read_text(encoding="utf-8-sig"))["project"]
        restored = spec["restore"]["projectPath"].replace("\\", "/")
        by_project = spec["restore"]["frameworks"]
        by_package = spec["frameworks"]
        if not by_project or by_project.keys() != by_package.keys():
            raise Unreadable(f"{file} names no target framework, or two different sets of them")
        if not restored.casefold().endswith(f"/{project}".casefold()):
            raise Unreadable(f"{file} is the restore of {restored}")
        top = restored[:-len(project)]
        references = {
            path.replace("\\", "/") for framework in by_project.values()
            for path in framework.get("projectReferences", {})}
        return Declared(
            projects=frozenset(
                path[len(top):] if path.casefold().startswith(top.casefold()) else path for path in references),
            packages=frozenset(
                package for framework in by_package.values() for package in framework.get("dependencies", {})),
            frameworks=frozenset(
                shared for framework in by_package.values() for shared in framework["frameworkReferences"]))
    except FileNotFoundError:
        raise Unreadable(f"{file} does not exist, so no restore of it ran") from None
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise Unreadable(f"{file} is not in the shape a restore writes: {error!r}") from error


def read_project_file(root: Path, project: str) -> Declared:
    """The references the project file spells out with no condition, which its restore must hold."""
    found: dict[str, set[str]] = {"ProjectReference": set(), "PackageReference": set(), "FrameworkReference": set()}
    try:
        document = ElementTree.parse(root / project).getroot()
    except (OSError, ElementTree.ParseError) as error:
        raise Unreadable(f"the project file does not parse: {error}") from error
    for group in document:
        for item in group:
            kind = str(item.tag).rsplit("}", 1)[-1]
            if kind not in found or "Condition" in group.attrib or "Condition" in item.attrib:
                continue
            found[kind] |= {
                name.strip() for name in item.get("Include", "").split(";") if name.strip() and "$(" not in name}
    directory = posixpath.dirname(project)
    return Declared(
        projects=frozenset(
            posixpath.normpath(posixpath.join(directory, path.replace("\\", "/")))
            for path in found["ProjectReference"]),
        packages=frozenset(found["PackageReference"]),
        frameworks=frozenset(found["FrameworkReference"]))


def read_declared(root: Path, project: str) -> Declared:
    """The restore's record, refused where it lacks a reference the project file spells out."""
    declared = read_assets(root, project)
    written = read_project_file(root, project)
    lost = sorted(
        name
        for held, spelled in (
            (declared.projects, written.projects),
            (declared.packages, written.packages),
            (declared.frameworks, written.frameworks))
        for name in spelled if name.casefold() not in folded(held))
    if lost:
        raise Unreadable(f"its restore does not hold {', '.join(lost)}, which the project file declares: restore again")
    return declared


def judge(project: str, layer: str, declared: Declared) -> list[str]:
    row = ROWS[layer]
    service = project.split("/")[2]
    projects = {service_project(service, own) for own in row.layers} | {block_project(block) for block in row.blocks}
    refused = [
        f"ProjectReference {path}" for path in sorted(declared.projects) if path.casefold() not in folded(projects)]
    if row.packages is not None:
        refused += [
            f"PackageReference {name}" for name in sorted(declared.packages)
            if name.casefold() not in folded(row.packages)]
    if row.frameworks is not None:
        refused += [
            f"FrameworkReference {name}" for name in sorted(declared.frameworks)
            if name.casefold() not in folded(row.frameworks)]
    return [f"{project} declares {reference}, which the *.{layer} row does not allow" for reference in refused]


def audit(root: Path) -> list[str]:
    projects = find_projects(root)
    # What tools/remove-service leaves of the last service (ADR-447). A tree that merely lost its services has no marker.
    if [entry.name for entry in (root / SERVICES).glob("*")] == [".gitkeep"]:
        return []
    if not projects:
        return [f"{SERVICES}/ holds no project, so nothing was judged"]

    findings: list[str] = []
    held = {project.split("/")[2] for project in projects}
    for directory in sorted(path.name for path in (root / SERVICES).iterdir() if path.is_dir()):
        if directory not in held:
            findings.append(f"{SERVICES}/{directory}/ holds no project, so nothing of it was judged")

    for project in projects:
        layer = layer_of(project)
        if layer is None:
            findings.append(
                f"{project} is no <Service>/<Service>.<layer>/<Service>.<layer>.csproj for a layer of the table "
                f"({', '.join(ROWS)}), so no row judges it")
            continue
        try:
            findings += judge(project, layer, read_declared(root, project))
        except Unreadable as error:
            findings.append(f"{project} could not be judged: {error}")
    return findings


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, default=REPO_ROOT)
    root = parser.parse_args(argv).repo.resolve()

    # Output stays ASCII: a runner's stdout encoding is not this gate's to assume.
    findings = audit(root)
    if findings:
        print(f"Declared-reference gate: {len(findings)} finding(s) against Section 4.2's table.\n")
        for finding in findings:
            print(f"  {finding}")
        return 1
    print(f"Declared-reference gate: {len(find_projects(root))} service project(s) declare only what Section 4.2 allows.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
