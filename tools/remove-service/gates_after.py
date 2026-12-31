#!/usr/bin/env python3
"""The gates that judge the tree a removal left: each passes on it, then fails on a mistake planted for it (ADR-447).

Run after remove_service.py, in a tree you can throw away. A part that cuts one more shared artefact adds its gate here.
"""

from __future__ import annotations

import argparse
import contextlib
import shutil
import subprocess
import sys
from collections.abc import Callable, Iterator
from dataclasses import dataclass
from pathlib import Path

CI = ".github/workflows/ci.yml"
PLANTED = "src/Services/Planted"
PIPELINE = ".github/pipeline-gate/pipeline_gate.py"
DOMAIN_NAMES = ".github/domain-name-gate/domain_name_gate.py"
CHAPTER = "docs/backend-architecture/01-planted.md"
OBSERVABILITY = "deploy/observability/check.py"
RULES = "deploy/observability/alerts/platform-alerts.yaml"
SCENARIO = "tools/game-day/scenarios/planted.py"
PLANTED_RULE = b"""
      - alert: Planted
        expr: planted_refused_total > 0
        annotations:
          runbook_url: docs/runbooks/outbox-broker.md
"""


@contextlib.contextmanager
def a_service_nobody_wired(root: Path) -> Iterator[None]:
    """A service with an image, as a render leaves it before anybody edits ci.yml."""
    image = root / PLANTED / "Planted.Api" / "Dockerfile"
    image.parent.mkdir(parents=True)
    try:
        image.write_text("FROM scratch\n", encoding="utf-8")
        yield
    finally:
        shutil.rmtree(root / PLANTED)


@contextlib.contextmanager
def a_chapter_that_names_a_service(root: Path) -> Iterator[None]:
    """A service, and a chapter that names it with no marker."""
    chapter = root / CHAPTER
    with a_service_nobody_wired(root):
        try:
            chapter.write_text("# Planted\n\nThe Planted service.\n", encoding="utf-8")
            yield
        finally:
            chapter.unlink(missing_ok=True)


@contextlib.contextmanager
def an_exclusion_nobody_selects(root: Path) -> Iterator[None]:
    """The last shard leaving out a namespace that has no shard, as a cut that forgot one would."""
    workflow = root / CI
    before = workflow.read_bytes()
    kept, term, rest = before.rpartition(b"FullyQualifiedName!~")
    try:
        workflow.write_bytes(kept + term + b"Planted.&" + term + rest)
        yield
    finally:
        workflow.write_bytes(before)


@contextlib.contextmanager
def an_alert_nothing_feeds(root: Path) -> Iterator[None]:
    """A loaded rule over a metric no source publishes, as a cut that forgot a removed service's alert would leave."""
    rules = root / RULES
    before = rules.read_bytes()
    try:
        rules.write_bytes(before + PLANTED_RULE)
        yield
    finally:
        rules.write_bytes(before)


@contextlib.contextmanager
def a_game_day_without_its_runbook(root: Path) -> Iterator[None]:
    """A script whose runbook is not there, as a cut that deleted the runbook alone would leave."""
    scenario = root / SCENARIO
    try:
        scenario.write_text('ALERT = "Planted"\n', encoding="utf-8")
        yield
    finally:
        scenario.unlink(missing_ok=True)


@dataclass(frozen=True)
class Gate:
    """A gate's command, the mistake planted for it, and what it has to say about that one."""

    command: tuple[str, ...]
    plant: Callable[[Path], contextlib.AbstractContextManager[None]]
    refusal: str


GATES = (
    Gate((PIPELINE, "filters"), a_service_nobody_wired, f"{PLANTED} is matched by no filter"),
    Gate((PIPELINE, "images"), a_service_nobody_wired, f"{PLANTED}/Planted.Api/Dockerfile is built by no entry"),
    Gate((PIPELINE, "shards"), an_exclusion_nobody_selects, "excludes Planted., which no shard"),
    Gate((DOMAIN_NAMES, "check"), a_chapter_that_names_a_service, f"{CHAPTER}:3 names Planted"),
    Gate((OBSERVABILITY,), an_alert_nothing_feeds, "Planted: reads `planted_refused_total`, which no C# instrument"),
    Gate(
        ("-m", "unittest", "discover", "-s", "tools/game-day", "-p", "test_coverage.py"),
        a_game_day_without_its_runbook,
        "scenarios/planted.py: no runbook of that name"),
)


def run(root: Path, gate: Gate) -> tuple[int, str]:
    done = subprocess.run(
        [sys.executable, "-X", "utf8", *gate.command],
        cwd=root,
        capture_output=True,
        text=True,
        encoding="utf-8")
    return done.returncode, done.stdout + done.stderr


def problems(root: Path, gates: tuple[Gate, ...] = GATES) -> list[str]:
    """What is wrong with each gate on this tree; a gate that is red already is not shown its mistake."""
    found: list[str] = []
    for gate in gates:
        name = " ".join(gate.command)
        code, said = run(root, gate)
        if code != 0:
            found.append(f"{name} fails on the tree the removal left:\n{said}")
            continue
        with gate.plant(root):
            code, said = run(root, gate)
        if code == 0:
            found.append(f"{name} passes over the mistake planted for it, so its pass above says nothing")
        elif gate.refusal not in said:
            found.append(f"{name} fails on the planted mistake for another reason than {gate.refusal!r}:\n{said}")
    return found


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="gates_after.py", description="Run the gates a removal has to leave green.")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parents[2])
    found = problems(parser.parse_args(argv).repo_root)
    for problem in found:
        print(f"gates_after.py: {problem}", file=sys.stderr)
    if not found:
        print(f"{len(GATES)} gates pass on what the removal left, and each refuses the mistake planted for it.")
    return 1 if found else 0


if __name__ == "__main__":
    raise SystemExit(main())
