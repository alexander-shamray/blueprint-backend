"""The test projects one integration shard runs, as a solution filter it builds instead of the whole solution.

A project is a shard's when any class it declares matches the shard's `selects`: a match by accident costs a build,
and `pipeline_gate.py stages` refuses a run in which a project carrying the category ran no integration test.
"""

from __future__ import annotations

import json
import os
import re
import sys
from collections.abc import Collection, Iterable
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOLUTION = ROOT / "Platform.slnx"

PROJECT = re.compile(r'Path="([^"]*Tests\.csproj)"')
TRAIT = re.compile(r"\bTrait(?:Attribute)?\s*\(([^)]*)\)")
LITERALS = re.compile(r'\s*"([^"]*)"\s*,\s*"([^"]*)"\s*')
NAMESPACE = re.compile(r"^\s*namespace\s+([\w.]+)", re.MULTILINE)
CLASS = re.compile(r"\b(?:class|record|struct)\s+(\w+)")


def integration_classes(root: Path = ROOT, without: Collection[str] = ()) -> dict[str, set[str]]:
    """Each test project carrying the category, by its solution path, with every class it declares.

    A name ends in the dot a test's full name has after its class, which a `selects` term may match on. `without` names
    the files and directories to read past, for a tree that is about to lose them.
    """
    found: dict[str, set[str]] = {}
    for project in PROJECT.findall((root / "Platform.slnx").read_text(encoding="utf-8")):
        names: set[str] = set()
        carries = False
        for path in sorted((root / project).parent.rglob("*.cs")):
            relative = path.relative_to(root)
            if any(gone.as_posix() in without for gone in (relative, *relative.parents)):
                continue
            text = path.read_text(encoding="utf-8-sig")
            for trait in TRAIT.findall(text):
                pair = LITERALS.fullmatch(trait)
                if pair is None:
                    raise SystemExit(f"{path}: Trait({trait}) is not two literals, so its category cannot be read")
                carries = carries or pair.groups() == ("Category", "Integration")
            spaces = NAMESPACE.findall(text) or [""]
            names |= {f"{space}.{name}.".lstrip(".") for space in spaces for name in CLASS.findall(text)}
        if carries:
            found[project] = names
    return found


def matches(selects: str, name: str) -> bool:
    """Whether a test of the class `name` passes a cascade of `FullyQualifiedName~` and `!~` terms."""
    for term in selects.split("&"):
        operator, _, value = term.partition("~")
        if operator not in ("FullyQualifiedName", "FullyQualifiedName!") or not value:
            raise SystemExit(f"{term!r} is not a FullyQualifiedName term")
        if (value in name) == operator.endswith("!"):
            return False
    return True


def projects(selects: str, classes: dict[str, set[str]]) -> list[str]:
    return sorted(project for project, names in classes.items() if any(matches(selects, name) for name in names))


def solution_filter(chosen: Iterable[str], solution: Path, at: Path) -> str:
    path = Path(os.path.relpath(solution, at.parent)).as_posix()
    return json.dumps({"solution": {"path": path, "projects": list(chosen)}}, indent=2) + "\n"


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print("usage: leg_projects.py <selects> <file.slnf>", file=sys.stderr)
        return 2
    chosen = projects(argv[0], integration_classes())
    if not chosen:
        print(f"::error::no test project holds a class {argv[0]!r} selects", file=sys.stderr)
        return 1
    at = Path(argv[1]).resolve()
    at.parent.mkdir(parents=True, exist_ok=True)
    at.write_text(solution_filter(chosen, SOLUTION, at), encoding="utf-8")
    print("\n".join(chosen))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
