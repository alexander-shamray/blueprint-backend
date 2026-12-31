#!/usr/bin/env python3
"""What CI removes, a job matrix: each service but the template and PENDING, then all once none is pending (ADR-443)."""

from __future__ import annotations

import json
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
from shared_tests import service_names

TOGETHER = f"every-service-but-{remove_service.TEMPLATE}"

# Two suites outside its own still need it: Privacy's, and the shared one that reads the domain projects (ADR-443).
PENDING = frozenset({"Ordering"})

# The fewest test projects that must have run a test, so a run that found few of them fails.
FLOOR = 20
FLOOR_TOGETHER = 12


def case(name: str, services: list[str], floor: int) -> dict[str, str | int]:
    return {"name": name, "services": " ".join(services), "floor": floor}


def cases(repo_root: Path) -> list[dict[str, str | int]]:
    services = [name for name in service_names(repo_root) if name != remove_service.TEMPLATE]
    alone = [case(name, [name], FLOOR) for name in services if name not in PENDING]
    if len(services) < 2 or PENDING.intersection(services):
        return alone
    return [*alone, case(TOGETHER, services, FLOOR_TOGETHER)]


if __name__ == "__main__":
    print(json.dumps(cases(Path(__file__).resolve().parents[2])))
