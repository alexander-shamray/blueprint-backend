"""The .proto files a removed service owned and a remaining project still compiles (ADR-443).

Each moves beside the contracts that stay, and what links it is pointed there. README.md says why.
"""

from __future__ import annotations

import os
import re
from pathlib import Path

from scaffold import Names, read, restore

KEPT = "src/BuildingBlocks/Common.Contracts/Protos"
PROJECT_ROOTS = ("src", "tests", "tools")
SKIPPED = frozenset({"bin", "obj", "node_modules"})
INCLUDE = re.compile(r'(?P<open>\bInclude=")(?P<path>[^"*;$]+\.proto)(?=")')


def tree_files(repo_root: Path, gone: list[str]) -> tuple[list[str], list[str]]:
    """The project files and the Dockerfiles the removal leaves, repository-relative."""
    doomed = frozenset(gone)
    projects: list[str] = []
    images: list[str] = []
    for root in PROJECT_ROOTS:
        for current, directories, files in os.walk(repo_root / root):
            here = Path(current).relative_to(repo_root).as_posix()
            directories[:] = sorted(d for d in directories if d not in SKIPPED and f"{here}/{d}" not in doomed)
            projects.extend(f"{here}/{name}" for name in sorted(files) if name.endswith(".csproj"))
            images.extend(f"{here}/{name}" for name in sorted(files) if name.startswith("Dockerfile"))
    return projects, images


def target(project: str, include: str) -> str:
    """The repository-relative path an item of a project names."""
    return os.path.normpath(os.path.join(os.path.dirname(project), include.replace("\\", "/"))).replace("\\", "/")


def repointed(project: str, text: str, moved: dict[str, str]) -> str:
    """A project file's text with each link to a moved .proto pointed at its new place."""
    def link(match: re.Match[str]) -> str:
        to = moved.get(target(project, match["path"]))
        if to is None:
            return match[0]
        return match["open"] + os.path.relpath(to, os.path.dirname(project)).replace("/", "\\")

    return INCLUDE.sub(link, text)


def without_owner(
    repo_root: Path,
    names: Names,
    gone: list[str],
    cut: tuple[str, ...] = (),
) -> tuple[dict[str, str], dict[str, str], list[str]]:
    """Each .proto to move by its new path, the files to rewrite for it, and the kept ones nothing links any longer.

    A project under `cut` loses its links to the service with what called it, so they keep nothing.
    """
    projects, images = tree_files(repo_root, gone)
    doomed = tuple(f"{path}/" for path in gone)
    texts = {project: read(repo_root, project) for project in projects}
    linked = {
        path
        for project, (text, _) in texts.items()
        for match in INCLUDE.finditer(text)
        if not ((path := target(project, match["path"])).startswith(doomed) and project.startswith(cut))
    }
    moved = {
        path: f"{KEPT}/{names.pascal}/{path.rsplit('/', 1)[1]}"
        for path in sorted(linked)
        if path.startswith(doomed) and (repo_root / path).is_file()
    }

    updated: dict[str, str] = {}
    for project, (text, newline) in texts.items():
        if (edited := repointed(project, text, moved)) != text:
            updated[project] = restore(edited, newline)

    # An image copies the owner's directory whole, so the directory is what its COPY lines name.
    homes = {path.rsplit("/", 1)[0]: to.rsplit("/", 1)[0] for path, to in moved.items()}
    for image in images if homes else []:
        text, newline = read(repo_root, image)
        lines = text.split("\n")
        for home, to in homes.items():
            lines = [line.replace(f"{home}/", f"{to}/") if line.startswith("COPY ") else line for line in lines]
        if (edited := "\n".join(lines)) != text:
            updated[image] = restore(edited, newline)

    kept = repo_root / KEPT
    unlinked = [
        path
        for proto in (sorted(kept.rglob("*.proto")) if kept.is_dir() else [])
        if (path := proto.relative_to(repo_root).as_posix()) not in linked and path not in moved.values()
    ]
    return moved, updated, unlinked
