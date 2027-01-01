"""A removed service out of the BFF: its part of the host, each link to its contract, and its keys in Compose (ADR-454).

A part is the files under `src/BFF` whose first line names the service; one with no part yet keeps its callers, and its
contract (ADR-443). The BFF's own grant, its realm client and its Secret go with the last hop under it (ADR-455).
"""

from __future__ import annotations

import json
import re
from pathlib import Path

from chart_files import DESCRIPTORS, HELM, PARTS
from recipe_files import without_blocks
from scaffold import Names, read, restore
from shared_tests import code_of, files_under, is_marked, others, without_references

BFF = "src/BFF"
# The BFF's projects and the stubs of what it calls, which link a contract for the part that goes.
CALLERS = (f"{BFF}/", "tests/Web.Bff.TestSupport/")
COMPOSE = (
    "deploy/compose/services/web-bff.yml",
    "deploy/compose/docker-compose.composite.yml",
    "deploy/compose/.env.example",
)

# The client the realm keeps for the BFF, and the line that presents it, as deploy/helm/smoke.sh reads it.
CLIENT = "web-bff"
PRESENTS = re.compile(r"(?m)^\s*[A-Za-z_][\w.]*\.AddHttpMessageHandler<(?:\w+\.)*ClientCredentialsHandler>\(")
GRANT = "clientCredentials"
CONSUMER = re.compile(r"\bAddConsumer<")
HOLDERS = re.compile(r'(?P<open>\{\{- define "commerce\.grantHolders" -\}\}\n)(?P<charts>(?:[\w-]+\n)*)')


def bff_part(repo_root: Path, names: Names) -> list[str]:
    """The BFF's files that go with the service."""
    root = repo_root / BFF
    paths = [path.relative_to(repo_root).as_posix() for path in files_under(root, ".cs")] if root.is_dir() else []
    left = others(repo_root, names.pascal)
    return [path for path in paths if is_marked(read(repo_root, path)[0], names.pascal, left)]


def leaves_the_grant_idle(repo_root: Path, part: list[str]) -> bool:
    """Whether the part holds the last hop under the BFF's own grant."""
    hops = {
        path.relative_to(repo_root).as_posix()
        for path in (files_under(repo_root / BFF, ".cs") if part else [])
        if PRESENTS.search(read(repo_root, path.relative_to(repo_root).as_posix())[0])
    }
    return bool(hops) and hops <= set(part)


def without_grant(repo_root: Path, names: Names, updated: dict[str, str]) -> dict[str, str]:
    """The BFF's releases without the client nothing presents, over the edits already made."""
    edits: dict[str, str] = {}
    left = others(repo_root, names.pascal)

    def edit(relative: str, change) -> None:
        text, newline = read(repo_root, relative)
        before = updated.get(relative, text).replace("\r\n", "\n")
        if (after := change(before)) != before:
            edits[relative] = restore(after, newline)

    def values(text: str) -> str:
        # False rather than absent, as every other chart with no grant states it (§15.4).
        stated = re.sub(rf"(?m)^  {GRANT}: true$", f"  {GRANT}: false", text)
        return without_blocks("values.yaml", stated, names.pascal, left)

    def descriptor(text: str) -> str:
        text = re.sub(rf'"{GRANT}", |, "{GRANT}"|"{GRANT}"', "", text)
        return re.sub(r'(?m)^ +"identity\.[\w.]+",\n', "", text)

    charts: set[str] = set()
    for path in sorted((repo_root / DESCRIPTORS).glob("*.json")):
        entry = json.loads(path.read_text(encoding="utf-8"))
        if entry["source"].startswith(f"{BFF}/"):
            charts.add(entry["chart"])
            edit(path.relative_to(repo_root).as_posix(), descriptor)
    for chart in sorted(charts):
        edit(f"{HELM}/{chart}/values.yaml", values)
    if (repo_root / PARTS).is_file():
        edit(
            PARTS,
            lambda text: HOLDERS.sub(
                lambda m: m["open"] + "".join(f"{c}\n" for c in m["charts"].split() if c not in charts),
                text))
    return edits


def without_consume(repo_root: Path, part: list[str]) -> dict[str, str]:
    """The BFF's releases without the consume signal, where the part held its last consumer (ADR-457)."""
    consumers = {
        path.relative_to(repo_root).as_posix()
        for path in (files_under(repo_root / BFF, ".cs") if part else [])
        if CONSUMER.search(code_of(read(repo_root, path.relative_to(repo_root).as_posix())[0]))
    }
    edits: dict[str, str] = {}
    if not consumers or not consumers <= set(part):
        return edits
    for path in sorted((repo_root / DESCRIPTORS).glob("*.json")):
        relative = path.relative_to(repo_root).as_posix()
        text, newline = read(repo_root, relative)
        if not json.loads(text)["source"].startswith(f"{BFF}/"):
            continue
        # A release that argued why it has no such series has nothing left to argue.
        after = re.sub(r'(?m)^ +"consumeExemption": ".*",\n', "", text.replace(', "consume"', ""))
        if after != text:
            edits[relative] = restore(after, newline)
    return edits


def without_bff_part(repo_root: Path, names: Names, part: list[str], updated: dict[str, str]) -> dict[str, str]:
    """The edits that go with those files; Compose's are over the ones already made."""
    edits: dict[str, str] = {}
    owned = f"src/Services/{names.pascal}"
    for project in files_under(repo_root / BFF, ".csproj") if part else []:
        if (edited := without_references(repo_root, project, [owned], {})) is not None:
            edits[project.relative_to(repo_root).as_posix()] = edited
    for image in sorted((repo_root / BFF).rglob("Dockerfile")) if part else []:
        relative = image.relative_to(repo_root).as_posix()
        text, newline = read(repo_root, relative)
        lines = text.split("\n")
        kept = [line for line in lines if not line.startswith(f"COPY {owned}/")]
        if len(kept) < len(lines):
            edits[relative] = restore("\n".join(kept), newline)

    left = others(repo_root, names.pascal)
    for relative in COMPOSE:
        if not (repo_root / relative).is_file():
            continue
        text, newline = read(repo_root, relative)
        before = updated.get(relative, text).replace("\r\n", "\n")
        if (after := without_blocks(relative, before, names.pascal, left)) != before:
            edits[relative] = restore(after, newline)
    return edits
