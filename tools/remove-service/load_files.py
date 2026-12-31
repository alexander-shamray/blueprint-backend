"""A removed service out of the SLO run and the stress run (ADR-450).

A run is an engine, which stays, and the journey it drives, which is the sample shop's. The journey goes with any
service its first line names, and the text that refuses the run takes its place, so that no run passes over nothing.
"""

from __future__ import annotations

import re
from pathlib import Path

from scaffold import Names, ScaffoldError, read, restore

OBSERVABILITY = "deploy/observability"
RUNS = ("slo", "stress")
README = f"{OBSERVABILITY}/README.md"
JOURNEY = "journey.js"
STAND_IN = "no-journey.js"

# shared_tests.REMOVED_WITH, in the comment of JavaScript, SQL or Markdown.
MARKER = re.compile(r"^(?://|--|<!--) Removed with: (?P<names>\w+(?:, \w+)*)(?: -->)?$")
# One service's reading, in a list of them.
READING = re.compile(r"^    \{\n        service: '(?P<name>\w+)',\n(?:        .*\n)*    \},\n", re.MULTILINE)


def goes_with(text: str, names: Names) -> bool:
    marker = MARKER.match(text.split("\n", 1)[0])
    return marker is not None and names.pascal in marker["names"].split(", ")


def without_load_runs(repo_root: Path, names: Names, updated: dict[str, str]) -> tuple[dict[str, str], list[str]]:
    """The edits, and the files that go."""
    edits: dict[str, str] = {}
    deleted: list[str] = []
    for run in RUNS:
        directory = repo_root / OBSERVABILITY / run
        if not directory.is_dir():
            continue
        for path in sorted(path for path in directory.iterdir() if path.is_file()):
            relative = path.relative_to(repo_root).as_posix()
            text, newline = read(repo_root, relative)
            if not goes_with(text, names):
                if (left := READING.sub(lambda m: "" if m["name"] == names.pascal else m.group(0), text)) != text:
                    edits[relative] = restore(left, newline)
            elif path.name != JOURNEY:
                deleted.append(relative)
            elif (directory / STAND_IN).is_file():
                edits[relative] = restore(*read(repo_root, f"{OBSERVABILITY}/{run}/{STAND_IN}"))
                deleted.append(f"{OBSERVABILITY}/{run}/{STAND_IN}")
            else:
                raise ScaffoldError(f"{relative} needs {names.pascal}, and there is no {STAND_IN} to take its place")
    links = [f"]({path.removeprefix(f'{OBSERVABILITY}/')})" for path in deleted if path.endswith(".md")]
    if links and (repo_root / README).is_file():
        text, newline = read(repo_root, README)
        text = updated.get(README, text).replace("\r\n", "\n")
        kept = [block for block in text.split("\n\n") if not any(link in block for link in links)]
        edits[README] = restore("\n\n".join(kept), newline)
    return edits, deleted
