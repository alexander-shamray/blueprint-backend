#!/usr/bin/env python3
"""What CI removes, a job matrix: each service but those in PENDING, then all of them in one tree once none is (ADR-446)."""

from __future__ import annotations

import json
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
from shared_tests import service_names

TOGETHER = "every-service"
EVERY = "--all"

# A service whose removal leaves a suite red goes here until its tests are cut; none does.
PENDING: frozenset[str] = frozenset()

# The fewest test projects that must have run a test, so a run that found few of them fails.
FLOOR = 20
FLOOR_TOGETHER = 10


def case(name: str, removes: str, floor: int) -> dict[str, str | int]:
    """One job: `removes` is what remove_service.py is handed."""
    return {"name": name, "removes": removes, "floor": floor}


def cases(repo_root: Path) -> list[dict[str, str | int]]:
    services = service_names(repo_root)
    alone = [case(name, name, FLOOR) for name in services if name not in PENDING]
    if len(services) < 2 or PENDING.intersection(services):
        return alone
    return [*alone, case(TOGETHER, EVERY, FLOOR_TOGETHER)]


def checked(repo_root: Path) -> list[dict[str, str | int]]:
    """The cases, none of them only where a removal emptied the platform and left its marker (ADR-447)."""
    found = cases(repo_root)
    if not found and [entry.name for entry in (repo_root / "src" / "Services").glob("*")] != [".gitkeep"]:
        raise SystemExit("no service to remove was read, so nothing would be checked")
    return found


if __name__ == "__main__":
    print(json.dumps(checked(Path(__file__).resolve().parents[2])))
