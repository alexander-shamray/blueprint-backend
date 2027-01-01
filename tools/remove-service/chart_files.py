"""A removed service's charts out of the deployment, with its part of the library chart and of the smoke run.

ADR-447, ADR-451. A descriptor names the tree its chart deploys, so it decides which charts go.
"""

from __future__ import annotations

import json
import re
from pathlib import Path

from scaffold import Names, ScaffoldError, read, restore
from shared_tests import goes, others

HELM = "deploy/helm"
CANARY = "deploy/canary"
DESCRIPTORS = f"{CANARY}/deployables"
UMBRELLA = f"{HELM}/platform/Chart.yaml"
LIBRARY = f"{HELM}/common/templates"
PARTS = f"{LIBRARY}/_parts.tpl"

# shared_tests.REMOVED_WITH, in the comment of a shell script or a Python suite, or of a Helm template.
MARKER = re.compile(r"^(?:# |\{\{- /\* )Removed with(?P<last> the last of)?: (?P<names>\w+(?:, \w+)*)(?: \*/\}\})?$")
MARKED = (f"{HELM}/smoke/*.sh", f"{CANARY}/*.py", f"{LIBRARY}/_*.tpl")
DEPENDENCY = re.compile(r"^(?:  #.*\n)*  - name: (?P<name>\S+)\n(?:    .*\n)+", re.MULTILINE)
WORKLOAD = re.compile(r"^workload:\n(?:  #.*\n)*  name: (?P<name>\S+)$", re.MULTILINE)
PEER = re.compile(r"^    - \{ workload: (?P<name>[\w-]+), port: \w+ \}")
PEERS = re.compile(r"^  (?:ingressFrom|egressTo):$")


def releases(repo_root: Path, names: Names) -> dict[str, str]:
    """The chart of each descriptor whose source is the service's, by the descriptor's path."""
    source = f"src/Services/{names.pascal}"
    found: dict[str, str] = {}
    for path in sorted((repo_root / DESCRIPTORS).glob("*.json")):
        entry = json.loads(path.read_text(encoding="utf-8"))
        if entry["source"] == source or entry["source"].startswith(f"{source}/"):
            found[path.relative_to(repo_root).as_posix()] = entry["chart"]
    return found


def without_peers(text: str, gone: set[str]) -> str:
    """A chart's values less each peer that is gone; a list left with none is stated empty, as the fence needs it."""
    lines = text.split("\n")
    kept = [line for line in lines if (peer := PEER.match(line)) is None or peer["name"] not in gone]
    if len(kept) == len(lines):
        return text
    return "\n".join(
        f"{line} []" if PEERS.match(line) and not kept[at + 1].startswith("    ") else line
        for at, line in enumerate(kept))


def without_charts(repo_root: Path, names: Names) -> tuple[dict[str, str], list[str]]:
    """The edits, and the files and directories that go."""
    edits: dict[str, str] = {}
    left = others(repo_root, names.pascal)
    marked = [
        path.relative_to(repo_root).as_posix()
        for pattern in MARKED for path in sorted(repo_root.glob(pattern))
        if goes(MARKER.match(path.read_text(encoding="utf-8").split("\n", 1)[0]), names.pascal, left)
    ]
    described = releases(repo_root, names)
    if not described:
        return edits, marked
    charts = set(described.values())

    text, newline = read(repo_root, UMBRELLA)
    listed = {entry["name"] for entry in DEPENDENCY.finditer(text)}
    if charts - listed:
        raise ScaffoldError(f"{UMBRELLA}: no dependency on {', '.join(sorted(charts - listed))}")
    kept = DEPENDENCY.sub(lambda entry: "" if entry["name"] in charts else entry.group(0), text)
    edits[UMBRELLA] = restore(kept, newline)

    if (repo_root / PARTS).is_file():
        text, newline = read(repo_root, PARTS)
        # A list of the library names a chart a line, and nothing else in the file is a bare name.
        edits[PARTS] = restore("\n".join(line for line in text.split("\n") if line not in charts), newline)

    gone: set[str] = set()
    for chart in sorted(charts):
        values = f"{HELM}/{chart}/values.yaml"
        if (workload := WORKLOAD.search(read(repo_root, values)[0])) is None:
            raise ScaffoldError(f"{values}: no `workload.name`, so nothing says which peers to take out")
        gone.add(workload["name"])
    for path in sorted((repo_root / HELM).glob("*/values.yaml")):
        relative = path.relative_to(repo_root).as_posix()
        text, newline = read(repo_root, relative)
        if path.parent.name not in charts and (kept := without_peers(text, gone)) != text:
            edits[relative] = restore(kept, newline)
    return edits, [*described, *(f"{HELM}/{chart}" for chart in sorted(charts)), *marked]
