"""A removed service out of ci.yml's path filters, images matrix and integration shards, and out of dependabot.yml.

ADR-447. The pipeline gate's `filters`, `images` and `shards` judge what is left of ci.yml, and the suite the other.
"""

from __future__ import annotations

import re
import sys
from collections.abc import Collection
from pathlib import Path

from scaffold import Names, read, restore

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / ".github/pipeline-gate"))

import leg_projects  # noqa: E402

CI = ".github/workflows/ci.yml"
DEPENDABOT = ".github/dependabot.yml"

LEG = re.compile(r"^ *- filter: (?P<filter>[\w-]+)$")
DOCKERFILE = re.compile(r"^ *dockerfile: (?P<path>\S+)$")
SHARD = re.compile(r"^ *- shard: \S+$")
SELECTED = re.compile(r"(?:^|\s)(?P<selects>FullyQualifiedName~(?P<name>[\w.]+)\S*)")
PULLS = re.compile(r"^ *(?:pulls: |run: bash \.github/pipeline-gate/shard_images\.sh pull )")
FILTERS = re.compile(r"^ *filters: \|$")
PATH_ITEM = re.compile(r"^ *- '(?P<path>[^'!*][^']*)'$")
SUITES = re.compile(r"^ *for suite in (?P<paths>\S+/.*); do$")
DIRECTORY = re.compile(r"^ *- /(?P<path>\S+)$")


def indent(line: str) -> int:
    return len(line) - len(line.lstrip())


def block_end(lines: list[str], start: int) -> int:
    """Past the last line indented deeper than the one that opens the block."""
    end = start + 1
    while end < len(lines) and lines[end].strip() and indent(lines[end]) > indent(lines[start]):
        end += 1
    return end


def cut(lines: list[str], start: int) -> None:
    """The block and the comment that opens it."""
    end = block_end(lines, start)
    first = start
    while first > 0 and lines[first - 1].startswith(" " * indent(lines[start]) + "#"):
        first -= 1
    del lines[first:end]


def is_gone(path: str, names: Names, gone: list[str]) -> bool:
    """Whether a path, or a pattern up to its first wildcard, is one of the removed trees or inside one."""
    fixed = path.split("*", 1)[0]
    return fixed == f"tests/{names.pascal}." or fixed.startswith(tuple(f"{tree}/" for tree in gone)) or fixed in gone


def without_images(lines: list[str], names: Names, gone: list[str]) -> set[str]:
    """Each removed Dockerfile's leg out of the matrix; the filters no other leg reads."""
    dropped: set[str] = set()
    kept: set[str] = set()
    for start in reversed([i for i, line in enumerate(lines) if LEG.match(line)]):
        name = LEG.match(lines[start])["filter"]
        built = [m["path"] for line in lines[start:block_end(lines, start)] if (m := DOCKERFILE.match(line))]
        if built and all(is_gone(path, names, gone) for path in built):
            dropped.add(name)
            cut(lines, start)
        else:
            kept.add(name)
    return dropped - kept


def without_filters(lines: list[str], dropped: set[str], names: Names, gone: list[str]) -> None:
    """Each dropped filter and the output that carries it, and each other filter's items for a removed path."""
    opens = next((i for i, line in enumerate(lines) if FILTERS.match(line)), None)
    if opens is None:
        return
    for name in dropped:
        header = f"{' ' * (indent(lines[opens]) + 2)}{name}:"
        if header in lines[opens:]:
            cut(lines, lines.index(header, opens))
    # Read again, since the block is shorter now, and a blank line does not end it as it ends a filter.
    end = next(
        (i for i in range(opens + 1, len(lines)) if lines[i].strip() and indent(lines[i]) <= indent(lines[opens])),
        len(lines))
    lines[opens:end] = [
        line for line in lines[opens:end]
        if (item := PATH_ITEM.match(line)) is None or not is_gone(item["path"], names, gone)
    ]
    lines[:] = [
        line for line in lines
        if not any(re.match(rf"^ +{re.escape(name)}: \$\{{\{{.*\.outputs\.{re.escape(name)} \}}\}}$", line)
                   for name in dropped)
    ]


def without_shard(lines: list[str], name: str) -> None:
    """The shard that selects the suites under `name`, and its exclusion from every other shard's filter."""
    selected = f"FullyQualifiedName~{name}"
    excluded = f"FullyQualifiedName!~{name}"
    for start in reversed([i for i, line in enumerate(lines) if SHARD.match(line)]):
        body = lines[start:block_end(lines, start)]
        if any(selected in re.split(r"[ &]", line) for line in body):
            cut(lines, start)
            for i, line in enumerate(lines):
                if excluded in line:
                    left = line.replace(f"&{excluded}", "").replace(f"{excluded}&", "")
                    # The last shard left excludes nothing, and a filter may not be empty: each name has a dot.
                    lines[i] = left.replace(excluded, "FullyQualifiedName~.")


def without_empty_shards(lines: list[str], repo_root: Path, gone: list[str]) -> None:
    """Each shard that no suite left in the tree answers, such as the API suites' once their services have gone."""
    if not (repo_root / "Platform.slnx").is_file():
        return
    left = leg_projects.integration_classes(repo_root, without=gone)
    found = [
        m for i, line in enumerate(lines) if SHARD.match(line)
        for body in lines[i:block_end(lines, i)] if (m := SELECTED.search(body))
    ]
    for shard in found:
        if not leg_projects.projects(shard["selects"], left):
            without_shard(lines, shard["name"])


def without_ci(
    repo_root: Path,
    names: Names,
    gone: list[str],
    lost: Collection[str] = (),
) -> dict[str, str]:
    """Both files less the service, where the tree has them.

    `gone` is what the removal deletes, and `lost` names the images no Compose file pins any longer.
    """
    edits: dict[str, str] = {}
    for relative in (CI, DEPENDABOT):
        if not (repo_root / relative).is_file():
            continue
        text, newline = read(repo_root, relative)
        lines = text.split("\n")
        if relative == CI:
            without_filters(lines, without_images(lines, names, gone), names, gone)
            without_shard(lines, f"{names.pascal}.")
            without_empty_shards(lines, repo_root, gone)
            lines = [
                " ".join(word for word in line.split(" ") if word not in lost) if PULLS.match(line) else line
                for line in lines
            ]
            lines = [
                line.replace(found["paths"], " ".join(path for path in found["paths"].split(" ") if path not in gone))
                if (found := SUITES.match(line)) else line
                for line in lines
            ]
        else:
            lines = [
                line for line in lines
                if (item := DIRECTORY.match(line)) is None or not is_gone(item["path"], names, gone)
            ]
        if (edited := "\n".join(lines)) != text:
            edits[relative] = restore(edited, newline)
    return edits
