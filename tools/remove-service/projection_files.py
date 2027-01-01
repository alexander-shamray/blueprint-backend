"""What a part of the BFF leaves in its store and its broker account, and what rebuilds the projection (ADR-456).

Which files go is their first line's to say (bff_files.py); this is what is left naming them. The order projection has
both, and the erasure, which goes with Privacy, the account alone (ADR-457).
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

from scaffold import Names, ScaffoldError, read, restore
from shared_tests import TOP_LEVEL_TYPE, code_of, files_under, is_marked, others

# Last, since that directory has a test_reference_services.py too.
sys.path.append(str(Path(__file__).resolve().parents[2] / "deploy/compose/rabbitmq"))

from check_permissions import branches  # noqa: E402

STORE = "src/BFF/Web.Bff.Persistence"
MIGRATIONS = f"{STORE}/Migrations"
MESSAGING = "src/BFF/Web.Bff/Messaging"
DEFINITIONS = "deploy/compose/rabbitmq/definitions.json"
ACCOUNT = "bff-svc"
SLNX = "Platform.slnx"
TOOLS = "tools"

# One entity of a model EF Core wrote, or its relations, which are a statement of their own.
ENTITY = re.compile(
    r'^(?P<indent> +)modelBuilder\.Entity\("(?P<type>[\w.]+)", b =>\n(?P=indent)    \{\n.*?^(?P=indent)    \}\);\n\n?',
    re.MULTILINE | re.DOTALL)
CONTRACTS = re.compile(r"\bCommon\.Contracts\.\w+\.V\d+\b")
SENT_TO = re.compile(r'"exchange:([\w.-]+)"')


def tools_of(repo_root: Path, names: Names) -> list[str]:
    """Each operator's tool whose entry point says it goes with the service, as its directory."""
    left = others(repo_root, names.pascal)
    return [
        entry.parent.relative_to(repo_root).as_posix()
        for entry in sorted((repo_root / TOOLS).glob("*/EntryPoint.cs"))
        if is_marked(read(repo_root, entry.relative_to(repo_root).as_posix())[0], names.pascal, left)
    ]


def designers_of(repo_root: Path, part: list[str]) -> list[str]:
    """The model EF Core wrote beside each migration that goes."""
    beside = [path.removesuffix(".cs") + ".Designer.cs" for path in part if path.startswith(f"{MIGRATIONS}/")]
    return [path for path in beside if (repo_root / path).is_file()]


def without_entities(repo_root: Path, gone: list[str]) -> dict[str, str]:
    """The snapshot, and the model of each migration that stays, less the entities whose types went."""
    types = {
        f"{Path(STORE).name}.{name}"
        for path in gone if path.startswith(f"{STORE}/") and not path.startswith(f"{MIGRATIONS}/")
        for name in TOP_LEVEL_TYPE.findall(code_of(read(repo_root, path)[0]))
    }
    edits: dict[str, str] = {}
    for path in files_under(repo_root / MIGRATIONS, ".cs") if types else []:
        relative = path.relative_to(repo_root).as_posix()
        if relative in gone or not path.name.endswith(("Designer.cs", "ModelSnapshot.cs")):
            continue
        text, newline = read(repo_root, relative)
        after = ENTITY.sub(lambda m: "" if m["type"] in types else m[0], text)
        # The blank line that set the last entity apart.
        after = re.sub(r"\n\n(#pragma warning restore| +\}\n)", r"\n\1", after)
        if named := sorted(name for name in types if f'"{name}"' in after):
            raise ScaffoldError(f"{relative}: still names {', '.join(named)}, which this tool cannot cut out of it")
        if after != text:
            edits[relative] = restore(after, newline)
    return edits


def without_heard(repo_root: Path, gone: list[str], updated: dict[str, str]) -> dict[str, str]:
    """The BFF's broker account less each context that only the files which went consume, and each exchange that only
    they send to."""
    went: list[str] = []
    stays: list[str] = []
    for path in files_under(repo_root / MESSAGING, ".cs"):
        relative = path.relative_to(repo_root).as_posix()
        (went if relative in gone else stays).append(read(repo_root, relative)[0])

    def contexts(texts: list[str]) -> set[str]:
        return {name for text in texts for name in CONTRACTS.findall(code_of(text))}

    def addresses(texts: list[str]) -> set[str]:
        return {f"{name}$" for text in texts for name in SENT_TO.findall(text)}

    lost = contexts(went) - contexts(stays)
    unsent = addresses(went) - addresses(stays)
    if not lost | unsent or not (repo_root / DEFINITIONS).is_file():
        return {}
    text, newline = read(repo_root, DEFINITIONS)
    definitions = json.loads(updated.get(DEFINITIONS, text))
    unheard = re.compile(rf"(?:MassTransit:Fault--)?(?:{'|'.join(map(re.escape, sorted(lost))) or '(?!)'}):")

    def left(pattern: str) -> str:
        heard = branches(pattern.removeprefix("^"))
        if heard is None:
            raise ScaffoldError(f"{DEFINITIONS}: {ACCOUNT}'s `{pattern}` is not a list of names")
        kept = [name for name in heard if not unheard.match(name) and name not in unsent]
        # Its groups opened, since one that lost a name has to be spelled again.
        spelled = "|".join(kept).replace(".", "\\.")
        return pattern if kept == heard else f"^({spelled})"

    for entry in definitions["permissions"]:
        if entry["user"] == ACCOUNT:
            entry.update({verb: left(entry[verb]) for verb in ("configure", "write", "read")})
    return {DEFINITIONS: restore(json.dumps(definitions, indent=2) + "\n", newline)}


def without_tools(repo_root: Path, tools: list[str], updated: dict[str, str]) -> dict[str, str]:
    """Platform.slnx without the projects of the tools that go."""
    text, newline = read(repo_root, SLNX)
    lines = updated.get(SLNX, text).replace("\r\n", "\n").split("\n")
    opens = tuple(f'<Project Path="{tool}/' for tool in tools)
    kept = [line for line in lines if not (opens and line.strip().startswith(opens))]
    return {SLNX: restore("\n".join(kept), newline)} if kept != lines else {}
