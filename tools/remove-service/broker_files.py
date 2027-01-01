"""A removed service out of what the broker's directory offers a service outside the platform, and of its gate's suite.

ADR-447. A page and a suite say so on their first line, and a page takes the grant beside it that has its name. The
example grant that stays loses the service's events.
"""

from __future__ import annotations

import re
from pathlib import Path

from scaffold import Names, read, restore
from simulator_files import LINK, goes_with

BROKER = "deploy/compose/rabbitmq"
README = f"{BROKER}/README.md"
EXAMPLE = f"{BROKER}/outside-service.json"

# The queue a responder answers on, which Privacy's source declares and no contract's name leads to.
QUEUES = {"Privacy": "privacy-completions"}


def without_part(grants: str, names: Names) -> str:
    """The definitions less each alternative that names the service's contracts, a fault of one among them, or its
    queue. None opens a group, since an account's own queues do."""
    contracts = rf"Common\\\\\.Contracts\\\\\.{names.pascal}\\\\\.V\d+:(?:\([\w|]+\)|\w+)(?:--)?\$"
    queue = re.escape(QUEUES.get(names.pascal, "")) + r"\$"
    return re.sub(rf"\|(?:{contracts}{f'|{queue}' if names.pascal in QUEUES else ''})", "", grants)


def without_broker_offer(repo_root: Path, names: Names) -> tuple[dict[str, str], list[str]]:
    """The edits, and the files that go."""
    broker = repo_root / BROKER
    marked = [path for pattern in ("*.md", "*.py") for path in sorted(broker.glob(pattern)) if goes_with(path, names)]
    grants = [grant for path in marked if path.suffix == ".md" and (grant := path.with_suffix(".json")).is_file()]
    gone = {path.name for path in (*marked, *grants)}

    edits: dict[str, str] = {}
    for path in sorted(broker.glob("*.md")) if gone else []:
        if path.name in gone:
            continue
        relative = f"{BROKER}/{path.name}"
        text, newline = read(repo_root, relative)
        # A row of the README that links what went is about it; any other link to it becomes its own words.
        kept = [
            line for line in text.split("\n")
            if relative != README or not line.lstrip().startswith("| ")
            or gone.isdisjoint(found["file"] for found in LINK.finditer(line))
        ]
        left = LINK.sub(
            lambda link: link[0][1:link[0].index("](")] if link["file"] in gone else link[0],
            "\n".join(kept))
        if left != text:
            edits[relative] = restore(left, newline)
    if (repo_root / EXAMPLE).is_file():
        text, newline = read(repo_root, EXAMPLE)
        if (left := without_part(text, names)) != text:
            edits[EXAMPLE] = restore(left, newline)
    return edits, [f"{BROKER}/{name}" for name in sorted(gone)]
