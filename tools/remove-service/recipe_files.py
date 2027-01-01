"""A removed service out of Compose's README: the blocks marked as its own, and its line of the gateway's recipe. A
Compose file marks a block the same way, behind a `#` (bff_files.py).

One file rather than a page a service, since chapters, runbooks and the seeders' tests cite it by its path and headings.
"""

from __future__ import annotations

import re
from pathlib import Path

from scaffold import Names, ScaffoldError, read, restore
from shared_tests import service_names

README = "deploy/compose/README.md"
OPENING = re.compile(
    r"^(?:(?P<prose><!--)| *#) Removed with(?P<last> the last of)?: (?P<names>\w+(?:, \w+)*)(?(prose) -->)$")
CLOSING = "<!-- /Removed with -->"
CLOSINGS = frozenset({CLOSING, "# /Removed with"})


def without_blocks(where: str, text: str, name: str, left: set[str]) -> str:
    """The text less each block that goes, and the blank line after it; `left` is the other services."""
    kept: list[str] = []
    opened: int | None = None
    goes = False
    after = False
    for number, line in enumerate(text.split("\n"), start=1):
        if (marker := OPENING.match(line)) is not None:
            if opened is not None:
                raise ScaffoldError(f"{where}:{number}: a block opens inside the one line {opened} opened")
            opened = number
            named = set(marker["names"].split(", "))
            goes = name in named and not (marker["last"] and named & left)
        # The blank line after a block that went; the one before it stays.
        elif after and not line:
            after = False
            continue
        after = False
        if not goes:
            kept.append(line)
        if line.strip() in CLOSINGS:
            if opened is None:
                raise ScaffoldError(f"{where}:{number}: closes a block nothing opened")
            opened, goes, after = None, False, goes
    if opened is not None:
        raise ScaffoldError(f"{where}:{opened}: the block is never closed")
    return "\n".join(kept)


def without_recipes(repo_root: Path, names: Names, updated: dict[str, str]) -> dict[str, str]:
    """The edit over those already made."""
    if not (repo_root / README).is_file():
        return {}
    text, newline = read(repo_root, README)
    before = updated.get(README, text).replace("\r\n", "\n")
    after = without_blocks(README, before, names.pascal, set(service_names(repo_root)) - {names.pascal})
    after = re.sub(rf"(?m)^export ReverseProxy__Clusters__{names.lower}__.*\n", "", after)
    return {README: restore(after, newline)} if after != before else {}
