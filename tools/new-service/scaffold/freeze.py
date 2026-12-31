"""What Catalog's removal keeps, so the scaffold still has a template (ADR-446). `template` reads it back."""

from __future__ import annotations

import json
from pathlib import Path

from scaffold import TEMPLATE, ScaffoldError, read, restore
from scaffold.render import (
    COMPOSE_DIR,
    COMPOSE_TEMPLATE_UNIT,
    MIGRATION_LABELS,
    classify,
    template_broker_permission,
    template_environment,
    template_redis_user,
)
from scaffold.template import SHARED, kept_as
from scaffold.verify import SCAN_ALLOW_LIST, allow_list_trees, load_scan_gate

HEADING = f"# --- The template {TEMPLATE} left behind, kept by tools/remove-service "


def freeze(repo_root: Path) -> dict[str, str]:
    """Each file to write as Catalog goes: what a render copies, and the entries it takes from shared files."""
    kept: dict[str, str] = {}
    for relative in [*classify(repo_root, MIGRATION_LABELS), f"{COMPOSE_DIR}/{COMPOSE_TEMPLATE_UNIT}"]:
        kept[kept_as(relative)] = restore(*read(repo_root, relative))
    entries = {
        "environment": template_environment(repo_root),
        "broker": template_broker_permission(repo_root),
        "redis": template_redis_user(repo_root),
    }
    kept[SHARED] = json.dumps(entries, indent=2, ensure_ascii=False) + "\n"
    return kept


def allowed(repo_root: Path, kept: dict[str, str]) -> tuple[str, list[str]] | None:
    """The allow-list file that covers the kept files, and an entry for each literal §15.1's scan finds in them.

    Each reason is the one already written for the same literal, so nothing is accepted here for the first time.
    """
    gate = load_scan_gate(repo_root)
    if gate is None:
        return None
    entries, problems = gate.read_allowed(repo_root / SCAN_ALLOW_LIST, {rule.id for rule in gate.RULES})
    if problems:
        raise ScaffoldError(f"{SCAN_ALLOW_LIST}: {problems[0]}")
    reasons = {(entry.rule, entry.fingerprint): entry.reason for entry in entries}
    lines: list[str] = []
    for relative, text in kept.items():
        for key in dict.fromkeys(finding.key() for finding in gate.scan_text(relative, text, gate.RULES)):
            path, rule, fingerprint = key
            if (reason := reasons.get((rule, fingerprint))) is None:
                raise ScaffoldError(f"{path}: the secret scan reports `{rule}` here and no entry accepts it yet")
            lines.append(f"{path} | {rule} | {fingerprint} | {reason}")
    if not lines:
        return None
    covers = allow_list_trees(repo_root, gate)
    home = max((prefix for prefix in covers if gate.covers_path(prefix, SHARED)), key=len, default=None)
    if home is None:
        raise ScaffoldError(f"no file under {SCAN_ALLOW_LIST} covers {SHARED}")
    return covers[home], [HEADING + "-" * max(3, 76 - len(HEADING)), "", *lines]
