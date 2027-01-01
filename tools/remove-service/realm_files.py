"""A removed service out of the realm Compose imports, and out of the lists its suites and its README keep by hand.

ADR-447. A role goes when the service, or its client, named it and nothing that is left does; the service's clients go
with their accounts and their scope mappings, and so does a login spelt as the service is.
"""

from __future__ import annotations

import json
import re
from pathlib import Path

from scaffold import HOSTS, Names, read, restore
from shared_tests import files_under

REALM = "deploy/compose/keycloak/realm-export.json"
LOGINS = "deploy/compose/README.md"
SUITES = (
    "tests/Common.Web.Tests/RealmImportTests.cs",
    "tests/Web.Bff.Tests/RealmClientTests.cs",
    "tests/Web.Bff.Tests/KeycloakIdentityTests.Hosts.cs",
)

# The client whose roles are the permissions (§11.5).
RESOURCE = "commerce-api"


def named_roles(texts: list[str], roles: set[str]) -> set[str]:
    """The roles a C# text names in a literal, past its comments."""
    literal = re.compile(rf'"({"|".join(map(re.escape, sorted(roles)))})"')
    return {
        role
        for text in texts
        for line in text.split("\n") if not line.lstrip().startswith("//")
        for role in literal.findall(line)
    }


def without_listed(lines: list[str], gone: set[str]) -> list[str]:
    """A C# list less each element of a line of its own that is one of these, or a `new(` that opens on one, and a
    theory's row that does."""
    one_of = "|".join(map(re.escape, sorted(gone)))
    element = re.compile(
        rf'^ +(?:"(?:{one_of})"|new\("(?:{one_of})",.*\)|(?P<row>\[InlineData\()"(?:{one_of})",.*\)\])(?P<comma>,?)$')
    kept: list[str] = []
    for line in lines:
        if (found := element.match(line)) is None:
            kept.append(line)
        elif not found["comma"] and found["row"] is None:
            kept[-1] = kept[-1].removesuffix(",")
    return kept


def without_logins(lines: list[str], login: str, roles: set[str]) -> list[str]:
    """The README's table of logins less the login's row and each role that went."""
    kept: list[str] = []
    for line in lines:
        cells = line.split(" | ")
        if len(cells) != 3 or not re.fullmatch(r"\| `[\w-]+`", cells[0]):
            kept.append(line)
        elif cells[0] != f"| `{login}`":
            held = [role for role in cells[2].removesuffix(" |").split(", ") if role.strip("`") not in roles]
            kept.append(" | ".join([*cells[:2], ", ".join(held) or "nothing"]) + " |")
    return kept


def without_realm(
    repo_root: Path,
    names: Names,
    gone: list[str],
    updated: dict[str, str],
    idle: frozenset[str] = frozenset(),
) -> dict[str, str]:
    """The edits, over those already made, for a tree that has the realm; `gone` is what the removal deletes.

    `idle` is each client of a host that stays and has nothing left to present it on (ADR-455).
    """
    if not (repo_root / REALM).is_file():
        return {}
    text, newline = read(repo_root, REALM)
    realm = json.loads(text)
    clients = {f"{names.lower}-{host.lower()}" for host in HOSTS} | idle
    mappings = realm["clientScopeMappings"]
    vocabulary = realm["roles"]["client"][RESOURCE]

    def mapped(is_own: bool) -> set[str]:
        """The roles the scope of the service's own clients maps, or of every other one."""
        entries = [entry for entry in mappings.get(RESOURCE, []) if (entry.get("client") in clients) == is_own]
        return {role for entry in entries for role in entry["roles"]}

    def named_under(directories: list[str], roles: set[str], past: tuple[str, ...] = ()) -> set[str]:
        paths = [path for path in directories if path.endswith(".cs")]
        paths.extend(
            path.relative_to(repo_root).as_posix()
            for directory in directories for path in files_under(repo_root / directory, ".cs"))
        kept = [path for path in paths if not path.startswith(past)]
        return named_roles([updated.get(path) or read(repo_root, path)[0] for path in kept], roles) if roles else set()

    # The whole of src/ is read only for a service that has a role to lose.
    own = [path for path in gone if path.startswith("src/")]
    lost = (named_under(own, {role["name"] for role in vocabulary}) | mapped(True)) - mapped(False)
    lost -= named_under(["src"], lost, tuple(path if path.endswith(".cs") else f"{path}/" for path in own))

    realm["roles"]["client"][RESOURCE] = [role for role in vocabulary if role["name"] not in lost]
    realm["clients"] = [client for client in realm["clients"] if client["clientId"] not in clients]
    for owner in list(mappings):
        mappings[owner] = [entry for entry in mappings[owner] if entry.get("client") not in clients]
        if not mappings[owner]:
            del mappings[owner]
    realm["users"] = [
        user for user in realm["users"]
        if user["username"] != names.lower and user.get("serviceAccountClientId") not in clients
    ]
    for user in realm["users"]:
        held = user.get("clientRoles", {})
        if RESOURCE in held:
            held[RESOURCE] = [role for role in held[RESOURCE] if role not in lost]
            if not held[RESOURCE]:
                del held[RESOURCE]
            if not held:
                del user["clientRoles"]

    if realm == json.loads(text):
        return {}
    edits = {REALM: restore(json.dumps(realm, indent=2, ensure_ascii=False) + "\n", newline)}

    def edit(relative: str, change) -> None:
        if not (repo_root / relative).is_file():
            return
        before, ending = read(repo_root, relative)
        if relative in updated:
            before = updated[relative].replace("\r\n", "\n")
        if (after := "\n".join(change(before.split("\n")))) != before:
            edits[relative] = restore(after, ending)

    for suite in SUITES:
        edit(suite, lambda lines: without_listed(lines, lost | clients))
    edit(LOGINS, lambda lines: without_logins(lines, names.lower, lost))
    return edits
