"""A removed service out of the BFF: its part of the host, each link to its contract, and its keys in Compose (ADR-454).

A part is the files under `src/BFF` whose first line names the service, `Program.<Service>.cs` among them. A service
with no part yet keeps its callers, and its contract stays for them (ADR-443).
"""

from __future__ import annotations

from pathlib import Path

from recipe_files import without_blocks
from scaffold import Names, read, restore
from shared_tests import files_under, is_marked, service_names, without_references

BFF = "src/BFF"
# The BFF's projects and the stubs of what it calls, which link a contract for the part that goes.
CALLERS = (f"{BFF}/", "tests/Web.Bff.TestSupport/")
COMPOSE = ("deploy/compose/services/web-bff.yml", "deploy/compose/docker-compose.composite.yml")


def bff_part(repo_root: Path, names: Names) -> list[str]:
    """The BFF's files that go with the service."""
    root = repo_root / BFF
    paths = [path.relative_to(repo_root).as_posix() for path in files_under(root, ".cs")] if root.is_dir() else []
    return [path for path in paths if is_marked(read(repo_root, path)[0], names)]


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

    left = set(service_names(repo_root)) - {names.pascal}
    for relative in COMPOSE:
        if not (repo_root / relative).is_file():
            continue
        text, newline = read(repo_root, relative)
        before = updated.get(relative, text).replace("\r\n", "\n")
        if (after := without_blocks(relative, before, names.pascal, left)) != before:
            edits[relative] = restore(after, newline)
    return edits
