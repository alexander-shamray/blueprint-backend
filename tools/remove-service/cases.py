#!/usr/bin/env python3
"""The services CI removes one at a time, as a job matrix: every one but the template and PENDING (ADR-439)."""

from __future__ import annotations

import json
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
from shared_tests import service_names

# Still used by the BFF's code, another service's or the composite fixture's, which the tool does not cut (ADR-439).
PENDING = frozenset({"Inventory", "Notifications", "Ordering"})


def cases(repo_root: Path) -> list[str]:
    return [name for name in service_names(repo_root) if name != remove_service.TEMPLATE and name not in PENDING]


if __name__ == "__main__":
    print(json.dumps(cases(Path(__file__).resolve().parents[2])))
