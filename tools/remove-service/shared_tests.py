"""What a removed service leaves behind in the test projects that are left (ADR-439, ADR-443).

README.md says what goes and what stays.
"""

from __future__ import annotations

import os
import re
from pathlib import Path

from kept_protos import repointed
from scaffold import Names, ScaffoldError, read, restore

SKIPPED = frozenset({"bin", "obj"})

# The whole-file marker: a suite that needs a service at run time and names none of its types.
REMOVED_WITH = re.compile(r"^// Removed with(?P<last> the last of)?: (?P<names>\w+(?:, \w+)*)$")

ELEMENT = re.compile(r'^[ \t]*<\w+\s[^<>]*?Include="(?P<include>[^"]*)"[^<>]*/>\n', re.MULTILINE)
GROUP = re.compile(r"\n?^[ \t]*<ItemGroup>(?P<items>.*?)</ItemGroup>\n", re.MULTILINE | re.DOTALL)
COMMENT = re.compile(r"<!--.*?-->", re.DOTALL)

# Read past, since a name in one is text: comments, then raw, verbatim and ordinary strings, then characters.
TEXT = re.compile(
    r"""//[^\n]*|/\*.*?\*/|\"{3,}.*?\"{3,}|\$?@\$?"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])'""",
    re.DOTALL)
# At column 0 only: a nested type's name is its owner's, and another file may use the same word.
TOP_LEVEL_TYPE = re.compile(
    r"^(?:(?:public|internal|file|sealed|static|abstract|partial|readonly|ref)\s+)*"
    r"(?:record\s+struct|record\s+class|class|record|struct|interface|enum)\s+(?P<name>\w+)",
    re.MULTILINE)


def code_of(text: str) -> str:
    """The C# with its comments and literals blanked."""
    return TEXT.sub(" ", text)


def files_under(directory: Path, suffix: str) -> list[Path]:
    found: list[Path] = []
    for current, directories, files in os.walk(directory):
        directories[:] = sorted(d for d in directories if d not in SKIPPED)
        found.extend(Path(current) / name for name in sorted(files) if name.endswith(suffix))
    return found


def goes(marker: re.Match[str] | None, name: str, left: set[str]) -> bool:
    """Whether what a marker opens goes with the service; `left` is the other services, which one of several awaits."""
    if marker is None:
        return False
    named = set(marker["names"].split(", "))
    return name in named and not (marker["last"] and named & left)


def is_marked(text: str, name: str, left: set[str]) -> bool:
    """Whether a C# file's first line says the file goes with the service."""
    return goes(REMOVED_WITH.match(text.split("\n", 1)[0].removeprefix("\ufeff")), name, left)


def others(repo_root: Path, name: str) -> set[str]:
    """Every service but this one."""
    return set(service_names(repo_root)) - {name}


def service_names(repo_root: Path) -> list[str]:
    services = repo_root / "src" / "Services"
    return sorted(path.name for path in services.iterdir() if path.is_dir()) if services.is_dir() else []


def projects_without(repo_root: Path, services: list[str]) -> list[Path]:
    """Every project under tests/ whose directory carries none of these services' names."""
    tests = repo_root / "tests"
    if not tests.is_dir():
        return []
    owned = tuple(f"{name}." for name in services)
    return [
        project
        for directory in sorted(tests.iterdir())
        if directory.is_dir() and not directory.name.startswith(owned)
        for project in files_under(directory, ".csproj")
    ]


def without_empty_groups(project: str) -> str:
    """The project text less each item group that holds nothing but comments."""
    return GROUP.sub(lambda m: m.group(0) if COMMENT.sub("", m.group("items")).strip() else "", project)


def without_references(repo_root: Path, project: Path, gone: list[str], moved: dict[str, str]) -> str | None:
    """The project file without each item that includes a removed path, or None where nothing in it changes."""
    relative = project.relative_to(repo_root).as_posix()
    before, newline = read(repo_root, relative)
    text = repointed(relative, before, moved)
    doomed = tuple(f"{path}/" for path in gone)

    def removed(include: str) -> bool:
        if "*" in include or ";" in include or "$(" in include:
            return False
        joined = os.path.normpath(os.path.join(os.path.dirname(relative), include.replace("\\", "/")))
        path = joined.replace("\\", "/")
        return path in gone or path.startswith(doomed)

    edited = ELEMENT.sub(lambda m: "" if removed(m.group("include")) else m.group(0), text)
    if edited == before:
        return None
    return restore(without_empty_groups(edited) if edited != text else edited, newline)


def named_by(repo_root: Path, gone: list[str]) -> re.Pattern[str] | None:
    """A use of a removed project's namespace, which §4.1 names after the project."""
    projects = sorted(
        {
            project.stem
            for path in gone if (repo_root / path).is_dir()
            for project in files_under(repo_root / path, ".csproj")
        },
        key=lambda name: (-len(name), name))
    if not projects:
        return None
    # `WebBff::Notifications.Devices.V1` and `Common.Contracts.Payments` are another assembly's.
    return re.compile(rf"(?<![\w.:])(?:global::)?(?:{'|'.join(map(re.escape, projects))})\b")


def doomed_files(repo_root: Path, project: Path, names: Names, uses: re.Pattern[str]) -> list[str]:
    """The project's files that cannot outlive the service: those that name it, and those that name them."""
    code: dict[str, str] = {}
    lost: set[str] = set()
    left = others(repo_root, names.pascal)
    for path in files_under(project.parent, ".cs"):
        relative = path.relative_to(repo_root).as_posix()
        text, _ = read(repo_root, relative)
        code[relative] = code_of(text)
        if is_marked(text, names.pascal, left) or uses.search(code[relative]):
            lost.add(relative)

    while lost:
        kept = {name for path, body in code.items() if path not in lost for name in TOP_LEVEL_TYPE.findall(body)}
        types = {name for path in lost for name in TOP_LEVEL_TYPE.findall(code[path])} - kept
        if not types:
            break
        needs = re.compile(rf"\b(?:{'|'.join(sorted(types))})\b")
        more = {path for path, body in code.items() if path not in lost and needs.search(body)}
        if not more:
            break
        lost |= more
    if code and len(lost) == len(code):
        raise ScaffoldError(
            f"{project.parent.relative_to(repo_root).as_posix()}: every file needs {names.pascal}, so removing it "
            f"would leave an empty suite; split what needs it into files of its own (ADR-439)")
    return sorted(lost)


def without_service(
    repo_root: Path,
    names: Names,
    gone: list[str],
    moved: dict[str, str],
) -> tuple[dict[str, str], list[str]]:
    """The remaining test projects' files to rewrite and to delete, for a service whose own paths are `gone`.

    Another service's own project is read as a shared one is.
    """
    updated: dict[str, str] = {}
    deleted: list[str] = []
    uses = named_by(repo_root, gone)
    if uses is None:
        return updated, deleted
    for project in projects_without(repo_root, [names.pascal]):
        if project.parent.relative_to(repo_root).as_posix() in gone:
            continue
        if (edited := without_references(repo_root, project, gone, moved)) is not None:
            updated[project.relative_to(repo_root).as_posix()] = edited
        deleted.extend(doomed_files(repo_root, project, names, uses))
    return updated, deleted
