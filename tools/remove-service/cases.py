#!/usr/bin/env python3
"""What CI removes, a job matrix: each service alone but those in PENDING, then all of them in one tree (ADR-446)."""

from __future__ import annotations

import json
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
from shared_tests import service_names

TOGETHER = "every-service"

# Not removed alone yet: the composite suite's fixture holds Catalog's types beside the parts of services that stay.
PENDING = frozenset({remove_service.TEMPLATE})

# The fewest test projects that must have run a test, so a run that found few of them fails.
FLOOR = 20
FLOOR_TOGETHER = 10


def case(name: str, services: list[str], floor: int) -> dict[str, str | int]:
    return {"name": name, "services": " ".join(services), "floor": floor}


def cases(repo_root: Path) -> list[dict[str, str | int]]:
    services = service_names(repo_root)
    alone = [case(name, [name], FLOOR) for name in services if name not in PENDING]
    return [*alone, case(TOGETHER, services, FLOOR_TOGETHER)] if len(services) > 1 else alone


if __name__ == "__main__":
    print(json.dumps(cases(Path(__file__).resolve().parents[2])))
