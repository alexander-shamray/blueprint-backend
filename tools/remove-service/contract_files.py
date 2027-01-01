"""The contracts of removed services nothing left names, with their samples, and a service's part of the map of personal
data (ADR-459).

A consumer names its contract by the type, so a removed service's contracts stay until the last of its consumers goes.
"""

from __future__ import annotations

import re
from pathlib import Path

from recipe_files import marked_line, without_blocks
from scaffold import Names, read, restore
from shared_tests import code_of, files_under, others

CONTRACTS = "src/BuildingBlocks/Common.Contracts"
SAMPLES = "tests/Platform.IntegrationTests/Contracts"
MAP = "docs/personal-data.md"
READ = ("src", "tests", "tools")
CONTEXT = re.compile(r"\bCommon\.Contracts\.(\w+)\.V\d")


def without_contracts(repo_root: Path, names: Names, gone: list[str], updated: dict[str, str]) -> list[str]:
    """Each directory of contracts, and of their samples, that no code left names; `gone` is what the removal deletes.

    A service removed earlier is asked again, since this one may have been the last to hear it.
    """
    left = others(repo_root, names.pascal)
    idle = {
        path.name for path in (repo_root / CONTRACTS).glob("*")
        if any(path.glob("V*/*.cs")) and path.name not in left
    }
    if not idle:
        return []
    doomed = tuple(f"{path}/" for path in gone)
    used: set[str] = set()
    between: dict[str, set[str]] = {name: set() for name in idle}
    for path in (path for directory in READ for path in files_under(repo_root / directory, ".cs")):
        relative = path.relative_to(repo_root).as_posix()
        if relative in gone or relative.startswith(doomed):
            continue
        text = updated[relative] if relative in updated else read(repo_root, relative)[0]
        if "Common.Contracts." not in text:
            continue
        own = next((n for n in idle if relative.startswith((f"{CONTRACTS}/{n}/", f"{SAMPLES}/{n}/"))), None)
        (used if own is None else between[own]).update(CONTEXT.findall(code_of(text)))
    # A contract one that stays is made of stays with it.
    waiting = list(used)
    while waiting:
        for name in between.get(waiting.pop(), set()) - used:
            used.add(name)
            waiting.append(name)
    return [
        f"{root}/{name}"
        for name in sorted(idle - used) for root in (CONTRACTS, SAMPLES) if (repo_root / root / name).is_dir()
    ]


def without_rows(text: str, names: Names, left: set[str]) -> str:
    """The map less the blocks and the rows that are the service's.

    A row is a service's by its second cell, the owner, by the chart its last cell names, or by a marker at its end.
    """
    chart = f"`deploy/helm/{names.lower}/"
    kept = []
    for line in without_blocks(MAP, text, names.pascal, left).split("\n"):
        cells = line.strip("| ").split(" | ") if line.startswith("| ") else []
        if cells and (cells[1:2] == [names.pascal] or chart in cells[-1] or marked_line(line, names.pascal, left)):
            continue
        kept.append(line)
    return "\n".join(kept)


def without_map(repo_root: Path, names: Names) -> dict[str, str]:
    """The map's edit."""
    if not (repo_root / MAP).is_file():
        return {}
    text, newline = read(repo_root, MAP)
    after = without_rows(text, names, others(repo_root, names.pascal))
    return {MAP: restore(after, newline)} if after != text else {}
