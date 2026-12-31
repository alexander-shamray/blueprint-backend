"""Which files may go on naming a sample service, and which this tool still owes a cut (ADR-447).

on-purpose.txt and owed.txt are the lists; README.md holds the rule.
"""

from __future__ import annotations

import json
from collections.abc import Iterable
from pathlib import Path

from scaffold import ScaffoldError

HERE = Path(__file__).resolve().parent
ON_PURPOSE = HERE / "on-purpose.txt"
OWED = HERE / "owed.txt"
MANIFEST = ".harness/manifest.json"


def read_list(source: Path) -> dict[str, str]:
    """A list's reasons by path."""
    found: dict[str, str] = {}
    for number, line in enumerate(source.read_text(encoding="utf-8").splitlines(), start=1):
        if not line.strip() or line.startswith("#"):
            continue
        path, _, reason = (part.strip() for part in line.partition(" | "))
        if not path or not reason:
            raise ScaffoldError(f"{source.name}:{number}: not `<path> | <reason>`")
        if path in found:
            raise ScaffoldError(f"{source.name}:{number}: {path} is there twice")
        found[path] = reason
    return found


def managed(repo_root: Path) -> frozenset[str]:
    """The harness's own files, which no session edits here."""
    manifest = repo_root / MANIFEST
    return frozenset(json.loads(manifest.read_text(encoding="utf-8"))["files"]) if manifest.is_file() else frozenset()


def covers(entry: str, path: str) -> bool:
    """A file by its name; a directory, or `tests/Common.`, by what starts with it."""
    return path == entry or entry.endswith(("/", ".")) and path.startswith(entry)


def entry_for(path: str, entries: Iterable[str]) -> str | None:
    """The longest entry that covers the path, so a line for one file outranks its directory's."""
    return max((entry for entry in entries if covers(entry, path)), key=len, default=None)


def not_on_purpose(repo_root: Path, paths: Iterable[str]) -> list[str]:
    """Those of the paths that a reader still has to decide on, an owed one among them."""
    purpose, owned = read_list(ON_PURPOSE), managed(repo_root)
    entries = [*purpose, *read_list(OWED)]
    return [path for path in paths if path not in owned and entry_for(path, entries) not in purpose]


def problems(repo_root: Path, paths: Iterable[str]) -> list[str]:
    """What the lists get wrong about the files that name a service once every service is removed."""
    purpose, owed, owned = read_list(ON_PURPOSE), read_list(OWED), managed(repo_root)
    found = [f"{path} is on both lists" for path in sorted(purpose.keys() & owed.keys())]
    used: set[str] = set()
    for path in paths:
        if path in owned:
            continue
        entry = entry_for(path, [*purpose, *owed])
        if entry is None:
            found.append(f"{path} names a sample service and is on neither {ON_PURPOSE.name} nor {OWED.name}")
        else:
            used.add(entry)
    for source, entries in ((ON_PURPOSE, purpose), (OWED, owed)):
        found.extend(f"{source.name}: no file needs the line for {entry}" for entry in entries if entry not in used)
    return found
