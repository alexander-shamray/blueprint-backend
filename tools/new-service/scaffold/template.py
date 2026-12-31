"""Where the template is read from: Catalog while the tree has it, and what its removal kept once it does not.

ADR-446 has the reason. There is one copy at any time: `freeze` runs only as tools/remove-service deletes Catalog.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

from scaffold import TEMPLATE, ScaffoldError, read

LIVE = f"src/Services/{TEMPLATE}"
FROZEN = "tools/new-service/template"
# No build, restore or gate that looks for a project or a C# file takes the kept copy for one.
SUFFIX = ".tmpl"
# The template's own entries in files every service shares, which its removal takes out of those files.
SHARED = f"{FROZEN}/shared.json"


def frozen(repo_root: Path) -> bool:
    return not (repo_root / LIVE).is_dir() and (repo_root / SHARED).is_file()


def kept_as(relative: str) -> str:
    """Where a template file stands once Catalog is gone."""
    return f"{FROZEN}/{relative}{SUFFIX}"


def template_files(repo_root: Path, roots: tuple[str, ...]) -> list[str]:
    """Every file of the template under these roots, by the path it has in Catalog."""
    base, suffix = (repo_root / FROZEN, SUFFIX) if frozen(repo_root) else (repo_root, "")
    return [
        relative
        for root in roots
        for path in sorted((base / root).rglob("*"))
        if path.is_file()
        and not {"bin", "obj"} & set((relative := path.relative_to(base).as_posix().removesuffix(suffix)).split("/"))
    ]


def read_template(repo_root: Path, relative: str) -> tuple[str, str]:
    """A template file as `read` gives it, by the path it has in Catalog."""
    return read(repo_root, kept_as(relative) if frozen(repo_root) else relative)


def shared_entry(repo_root: Path, key: str) -> Any:
    """The template's own entry in a shared file, or None while the shared file still holds it."""
    if not frozen(repo_root):
        return None
    entries = json.loads(read(repo_root, SHARED)[0])
    if key not in entries:
        raise ScaffoldError(f"{SHARED} holds no `{key}`; restore the file as Catalog's removal wrote it")
    return entries[key]
