"""A removed service out of the messaging gate's comparison: its row stays, and a line says so (ADR-452)."""

from __future__ import annotations

import sys
from pathlib import Path

from scaffold import Names, read, restore

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / ".github/messaging-gate"))

import messaging_gate  # noqa: E402

GATE = ".github/messaging-gate"
REMOVED = f"{GATE}/removed.txt"
TABLE = "docs/backend-architecture/appendix-e-reference-domain.md"

HEADING = """\
# Services tools/remove-service took out, whose rows the appendix's table of messages still has: the tool edits no
# appendix (ADR-452). Take the service's row out of the table, then its line out of here, and then what the gate says of
# the rows that are left.
"""


def without_messages(repo_root: Path, names: Names) -> dict[str, str]:
    """The line, where the tree has the gate and the table a row for the service."""
    if not (repo_root / GATE).is_dir() or not (repo_root / TABLE).is_file():
        return {}
    if names.pascal not in messaging_gate.read_table(read(repo_root, TABLE)[0]):
        return {}
    text, newline = read(repo_root, REMOVED) if (repo_root / REMOVED).is_file() else (HEADING, "\n")
    already = {line for line in text.split("\n") if line and not line.startswith("#")}
    return {REMOVED: restore(HEADING + "".join(f"{name}\n" for name in sorted(already | {names.pascal})), newline)}
