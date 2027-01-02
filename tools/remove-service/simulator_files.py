"""A removed service's third parties out of the tree: the simulator of each, its protocol, and the override that starts it.

ADR-447. So go the object store (ADR-458) and the runs that place an order (ADR-460, ADR-461). Each says so on its first
line, or under its `#!`, and a README or a project file that says so speaks for its directory.
"""

from __future__ import annotations

import re
from pathlib import Path

from bff_files import COMPOSE as BLOCKED
from recipe_files import without_blocks
from scaffold import Names, read, restore
from shared_tests import others

PROTOCOLS = "docs/protocols"
README = f"{PROTOCOLS}/README.md"
COMPOSE = "deploy/compose"
MIRROR = f"{COMPOSE}/images/Dockerfile"
SLNX = "Platform.slnx"
MAIN_RED = ".github/workflows/main-red.yml"
# Files that stay and hold a marked block of a run that goes.
WITH_BLOCKS = (
    ".github/workflows/compose.yml",
    ".github/release-gate/README.md",
    ".github/pin-age/README.md",
    ".github/pin-age/pin_age.py",
    ".github/pin-age/test_pin_age.py",
    "tools/rename-product/test_rename_product.py",
)
# What the cluster run states for each release, a block each.
RELEASES = "tools/cluster/releases.json"
DIRECTORIES = (
    "deploy/compose/*-simulator/README.md",
    "deploy/compose/object-store/edge.conf",
    "deploy/objectstore/README.md",
    "tools/game-day/README.md",
    "tools/cluster/README.md",
    "tools/*-simulator/*.csproj",
    "tests/*Simulator.Tests/*.csproj",
)
FILES = (
    "deploy/compose/docker-compose.*.yml",
    ".github/workflows/*-simulator.yml",
    ".github/workflows/object-store.yml",
    ".github/workflows/game-day.yml",
    ".github/workflows/cluster.yml",
    ".github/workflows/release-gate.yml",
    ".github/release-gate/*.py",
    "deploy/compose/*.sh",
    f"{PROTOCOLS}/*.yaml",
    f"{PROTOCOLS}/*.md",
    "tools/*/test_*.py",
)

# shared_tests.REMOVED_WITH, in the comment of YAML, Markdown or XML.
MARKER = re.compile(r"^(?:# |<!-- )Removed with: (?P<names>\w+(?:, \w+)*)(?: -->)?$")
PINNED = re.compile(r"^ +image: (?P<image>\S+)", re.MULTILINE)
MIRRORED = re.compile(r"^FROM (?P<image>\S+)(?: AS (?P<stage>\S+))?\n", re.MULTILINE)
WORKFLOW_NAME = re.compile(r"^name: (?P<name>.+)$", re.MULTILINE)
LINK = re.compile(r"\[[^\]]*\]\((?P<file>[\w.-]+)\)")


def goes_with(path: Path, names: Names) -> bool:
    first, *rest = path.read_text(encoding="utf-8-sig").split("\n", 2)
    marker = MARKER.match(rest[0] if first.startswith("#!") and rest else first)
    return marker is not None and names.pascal in marker["names"].split(", ")


def without_rows(text: str, gone: set[str]) -> str:
    """The table less each row whose document is gone; a row whose page alone is gone keeps a dash in its place."""
    kept: list[str] = []
    for line in text.split("\n"):
        linked = {found["file"] for found in LINK.finditer(line)}
        if line.startswith("| "):
            if any(name.endswith(".yaml") for name in linked & gone):
                continue
            line = LINK.sub(lambda found: "—" if found["file"] in gone else found.group(0), line)
        kept.append(line)
    return "\n".join(kept)


def without_releases(text: str, names: Names) -> str:
    """The values less each block of a release of the service's, which is its name, alone or before a host's."""
    left = re.sub(rf'(?m)^  "{names.lower}(?:-\w+)?": \{{\n(?:    .*\n)*  \}},?\n', "", text)
    return re.sub(r"  \},\n\}\n$", "  }\n}\n", left)


def without_images(repo_root: Path, names: Names, gone: list[str]) -> dict[str, str]:
    """Dependabot's mirror less each image that only a removed Compose file, or a block of one, pinned."""
    if not (repo_root / MIRROR).is_file():
        return {}
    before: set[str] = set()
    after: set[str] = set()
    left = others(repo_root, names.pascal)
    for path in [*(repo_root / COMPOSE).glob("*.yml"), *(repo_root / COMPOSE / "services").glob("*.yml")]:
        relative = path.relative_to(repo_root).as_posix()
        text = read(repo_root, relative)[0]
        before |= set(PINNED.findall(text))
        if relative in BLOCKED:
            text = without_blocks(relative, text, names.pascal, left)
        after |= set() if relative in gone else set(PINNED.findall(text))
    text, newline = read(repo_root, MIRROR)
    kept = MIRRORED.sub(lambda line: "" if line["image"] in before - after else line.group(0), text)
    return {MIRROR: restore(kept, newline)} if kept != text else {}


def lost_stages(repo_root: Path, edits: dict[str, str]) -> set[str]:
    """The names CI pulls an image by that these edits take out of the mirror."""
    if MIRROR not in edits:
        return set()
    before, after = read(repo_root, MIRROR)[0], edits[MIRROR].replace("\r\n", "\n")
    return {line["stage"] for line in MIRRORED.finditer(before)} - {line["stage"] for line in MIRRORED.finditer(after)}


def without_simulators(
    repo_root: Path,
    names: Names,
    updated: dict[str, str],
    gone: list[str],
) -> tuple[dict[str, str], list[str]]:
    """The edits over those already made, and the files and directories that go beside those `gone` already."""
    def found(patterns: tuple[str, ...]) -> list[Path]:
        return [path for pattern in patterns for path in sorted(repo_root.glob(pattern)) if goes_with(path, names)]

    directories = [path.parent.relative_to(repo_root).as_posix() for path in found(DIRECTORIES)]
    files = [path.relative_to(repo_root).as_posix() for path in found(FILES)]
    edits = without_images(repo_root, names, [*gone, *files])
    if (repo_root / README).is_file():
        text, newline = read(repo_root, README)
        if (left := without_rows(text, {Path(path).name for path in files if path.startswith(PROTOCOLS)})) != text:
            edits[README] = restore(left, newline)
    for relative in WITH_BLOCKS:
        if (repo_root / relative).is_file():
            text, newline = read(repo_root, relative)
            if (left := without_blocks(relative, text, names.pascal, others(repo_root, names.pascal))) != text:
                edits[relative] = restore(left, newline)
    if (repo_root / RELEASES).is_file():
        text, newline = read(repo_root, RELEASES)
        if (left := without_releases(text, names)) != text:
            edits[RELEASES] = restore(left, newline)
    workflows = [WORKFLOW_NAME.search(read(repo_root, path)[0]) for path in files if path.startswith(".github/")]
    if workflows and (repo_root / MAIN_RED).is_file():
        text, newline = read(repo_root, MAIN_RED)
        watched = {f"      - {found['name']}" for found in workflows if found is not None}
        edits[MAIN_RED] = restore("\n".join(line for line in text.split("\n") if line not in watched), newline)
    if directories and (repo_root / SLNX).is_file():
        text, newline = read(repo_root, SLNX)
        text = updated.get(SLNX, text).replace("\r\n", "\n")
        projects = tuple(f'    <Project Path="{directory}/' for directory in directories)
        edits[SLNX] = restore(
            "".join(line for line in text.splitlines(keepends=True) if not line.startswith(projects)),
            newline)
    return edits, [*directories, *files]
