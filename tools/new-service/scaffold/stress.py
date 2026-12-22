"""The rendered host's entry in ADR-157's stress override, which Common.Web's suite holds for every host that
exports telemetry (ADR-160). Placed after the template's own entry, which must be there once.
"""

from __future__ import annotations

from pathlib import Path

from . import TEMPLATE, Names, read, require_once, restore
from .render import COMPOSE_DIR

STRESS_OVERRIDE = f"{COMPOSE_DIR}/docker-compose.stress.yml"


def sampled(host_key: str) -> str:
    """One host's whole entry, and the blank line that ends it."""
    return f"  {host_key}:\n    environment:\n      <<: *trace-sampling\n\n"


def update_stress(repo_root: Path, names: Names) -> str:
    text, newline = read(repo_root, STRESS_OVERRIDE)
    anchor = sampled(f"{TEMPLATE.lower()}-api")
    require_once(text, anchor, "stress override")
    return restore(text.replace(anchor, anchor + sampled(f"{names.lower}-{names.host.lower()}")), newline)
