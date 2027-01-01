"""A removed service out of the messaging gate's comparison: its row stays, and a line says so (ADR-452).

What the BFF consumed by the files that go with the service is a line of its own, since the BFF's row stays (ADR-456).
"""

from __future__ import annotations

import sys
from pathlib import Path

from scaffold import Names, read, restore
from shared_tests import files_under

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / ".github/messaging-gate"))

import messaging_gate  # noqa: E402

BFF = "src/BFF"
GATE = ".github/messaging-gate"
REMOVED = f"{GATE}/removed.txt"
TABLE = "docs/backend-architecture/appendix-e-reference-domain.md"

HEADING = """\
# Services tools/remove-service took out, whose rows the appendix's table of messages still has: the tool edits no
# appendix (ADR-452). Take the service's row out of the table, then its line out of here, and then what the gate says of
# the rows that are left. `<host> consumes <event>` is an event a host that stays heard by a part that went: take it out
# of the host's row, then its line out of here (ADR-456).
"""


def unheard(repo_root: Path, part: list[str]) -> set[str]:
    """`<host> consumes <event>`, for each event that only the BFF's files which go consume."""
    if not part:
        return set()

    def consumed(paths) -> set[str]:
        return {
            event for path in paths
            for event in messaging_gate.BOUND_EVENT.findall(messaging_gate.without_comments(read(repo_root, path)[0]))
        }

    host = next(name for name, root in messaging_gate.host_directories(repo_root).items() if root == repo_root / BFF)
    stays = {path.relative_to(repo_root).as_posix() for path in files_under(repo_root / BFF, ".cs")} - set(part)
    return {f"{host} consumes {event}" for event in consumed(part) - consumed(stays)}


def without_messages(repo_root: Path, names: Names, part: list[str]) -> dict[str, str]:
    """The lines, where the tree has the gate and the table a row for the service."""
    if not (repo_root / GATE).is_dir() or not (repo_root / TABLE).is_file():
        return {}
    if names.pascal not in messaging_gate.read_table(read(repo_root, TABLE)[0]):
        return {}
    text, newline = read(repo_root, REMOVED) if (repo_root / REMOVED).is_file() else (HEADING, "\n")
    already = {line for line in text.split("\n") if line and not line.startswith("#")}
    return {REMOVED: restore(
        HEADING + "".join(f"{name}\n" for name in sorted(already | {names.pascal} | unheard(repo_root, part))),
        newline)}
