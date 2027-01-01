#!/usr/bin/env python3
"""Remove a service, the mirror of tools/new-service (ADR-062, ADR-102, ADR-439).

README.md owns what it deletes, reverts, skips and refuses.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import sys
import tempfile
from collections.abc import Sequence
from dataclasses import dataclass, field
from pathlib import Path, PurePosixPath

NEW_SERVICE = Path(__file__).resolve().parents[1] / "new-service"
sys.path.insert(0, str(NEW_SERVICE))

from new_service import NAME  # noqa: E402
from scaffold import HOSTS, TEMPLATE, Names, ScaffoldError, read, restore  # noqa: E402
from scaffold.composite import (  # noqa: E402
    COMPOSITE_COMPOSE,
    COMPOSITE_DEFAULTS,
    COMPOSITE_DOCKERFILE,
    COMPOSITE_FILES,
    COMPOSITE_PROJECT,
    COMPOSITE_ROOT,
    COMPOSITE_SERVICE,
    ENDPOINT_PORT,
    EXPOSE,
    HOST_CLOSE,
    HOST_OPEN,
    HOST_PREFIX,
    HOST_TABLE,
    service_block,
)
from scaffold.freeze import allowed, freeze  # noqa: E402
from scaffold.render import (  # noqa: E402
    COMPOSE_INDEX,
    ENV_MARKER,
    REDIS_USERS,
    compose_unit,
)
from scaffold.stress import STRESS_OVERRIDE  # noqa: E402
from scaffold.template import FROZEN  # noqa: E402
from scaffold.verify import SCAN_ALLOW_LIST, load_scan_gate  # noqa: E402
from alert_files import without_alerts  # noqa: E402
from bff_files import (  # noqa: E402
    CALLERS,
    CLIENT,
    GRANT,
    PRESENTS,
    SIGNS,
    STORE,
    bff_part,
    holds_the_last,
    without_bff_part,
    without_capability,
    without_consume,
)
from broker_files import without_broker_offer  # noqa: E402
from chart_files import without_charts  # noqa: E402
from ci_files import without_ci  # noqa: E402
from contract_files import without_contracts, without_map  # noqa: E402
from kept_protos import without_owner  # noqa: E402
from load_files import without_load_runs  # noqa: E402
from message_files import without_messages  # noqa: E402
from named_files import ON_PURPOSE, not_on_purpose  # noqa: E402
from projection_files import (  # noqa: E402
    designers_of,
    tools_of,
    without_entities,
    without_heard,
    without_tools,
)
from realm_files import without_realm  # noqa: E402
from recipe_files import without_recipes  # noqa: E402
from route_files import without_routes  # noqa: E402
from simulator_files import lost_stages, without_simulators  # noqa: E402
from shared_tests import service_names, without_service  # noqa: E402

SLNX = "Platform.slnx"
COMPOSITE_STRESS = "deploy/compose/docker-compose.composite.stress.yml"
# Each place ADR-092's holders are written out: an erasure request waits for every one of them to answer.
HOLDER_LISTS = (
    "deploy/compose/services/privacy.yml",
    COMPOSITE_COMPOSE,
    "tests/Privacy.TestSupport/PrivacyApiFactory.cs",
)
HOLDER = re.compile(r'(?P<key>Privacy(?:__|:)Responders(?:__|:))(?P<index>\d+)(?P<rest>[^"\n]*(?:"\] = )?"(?P<holder>[a-z-]+)")')
HOP = re.compile(r'        "[\w-]+": \{ "Address": "http://127\.0\.0\.1:(?P<port>\d+)" \}(?P<comma>,?)$')
HELM_SMOKE = "deploy/helm/smoke/privacy.sh"
HELM_HOLDERS = re.compile(r"^(PRIVACY_HOLDERS=')([^'\n]+)(')$", re.MULTILINE)
INFRA_ONLY = "deploy/compose/docker-compose.infra-only.yml"
BROKER_DEFINITIONS = "deploy/compose/rabbitmq/definitions.json"

# The scaffold writes this heading above the entries it adds to an allow-list
# file, and the heading is the only thing that says whose block it is.
RENDERED_HEADING = re.compile(r"# --- (\w+), rendered by tools/new-service -+")

# What a mention search never reads: build output, VCS state, session state and
# the sibling worktrees, each a copy of the tree rather than part of it.
SKIP_DIRS = frozenset({".git", "bin", "obj", "node_modules", "artifacts", "TestResults", ".remember"})
SKIP_PATHS = frozenset({".claude/worktrees"})
MAX_MENTION_BYTES = 2_000_000


@dataclass
class Plan:
    """Everything the run would change, before any of it is."""

    deleted: list[str] = field(default_factory=list)
    updated: dict[str, str] = field(default_factory=dict)
    absent: list[str] = field(default_factory=list)
    moved: dict[str, str] = field(default_factory=dict)


def once(found: list, what: str, where: str, *, required: bool, plan: Plan) -> bool:
    """True when exactly one match; a miss is skipped, reported, or refused by need."""
    if len(found) > 1:
        raise ScaffoldError(f"{where}: {len(found)} {what}; this script removes one and will not guess which")
    if not found:
        if required:
            raise ScaffoldError(f"{where}: no {what}. Nothing here says the service is wired in as rendered")
        plan.absent.append(f"{where}: no {what}")
        return False
    return True


def service_roots(repo_root: Path, names: Names) -> list[str]:
    """The directories that are the service's own, repository-relative."""
    tests = repo_root / "tests"
    prefix = f"{names.pascal}."
    owned = (
        sorted(path.name for path in tests.iterdir() if path.is_dir() and path.name.startswith(prefix))
        if tests.is_dir()
        else []
    )
    return [f"src/Services/{names.pascal}", *(f"tests/{name}" for name in owned)]


def without_solution_entries(repo_root: Path, names: Names, plan: Plan) -> str:
    """The service's folder and every tests/<Name>. entry out of Platform.slnx."""
    text, newline = read(repo_root, SLNX)
    lines = text.splitlines(keepends=True)

    folder = f'  <Folder Name="/src/Services/{names.pascal}/">\n'
    starts = [i for i, line in enumerate(lines) if line == folder]
    once(starts, f"`{folder.strip()}` folder", SLNX, required=True, plan=plan)
    end = lines.index("  </Folder>\n", starts[0])
    del lines[starts[0]:end + 1]

    entry = re.compile(rf'^\s*<Project Path="tests/{re.escape(names.pascal)}\.[^"]*" />$')
    kept = [line for line in lines if not entry.match(line.rstrip("\r\n"))]
    if len(kept) == len(lines):
        plan.absent.append(f"{SLNX}: no tests/{names.pascal}. project entries")
    return restore("".join(kept), newline)


def without_compose_include(repo_root: Path, names: Names, plan: Plan) -> str:
    """The index's one include line for the service's unit."""
    text, newline = read(repo_root, COMPOSE_INDEX)
    include = f"  - {compose_unit(names).removeprefix('deploy/compose/')}"
    lines = text.split("\n")
    at = [i for i, line in enumerate(lines) if line == include]
    once(at, f"`{include.strip()}` line", COMPOSE_INDEX, required=True, plan=plan)
    del lines[at[0]]
    return restore("\n".join(lines), newline)


def without_infra_only_pair(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """Both halves of the pair out of the excluded-profile override."""
    text, newline = read(repo_root, INFRA_ONLY)
    key = re.compile(rf"  {re.escape(names.lower)}-(migrator|api|worker):")
    lines = text.split("\n")
    kept: list[str] = []
    dropped: list[str] = []
    skipping = False
    for line in lines:
        if (match := key.fullmatch(line)) is not None:
            dropped.append(match.group(1))
            skipping = True
        elif skipping and line.startswith("    "):
            continue
        else:
            skipping = False
            kept.append(line)
    if not dropped:
        plan.absent.append(f"{INFRA_ONLY}: no {names.lower}-* pair")
        return None
    # A service with both hosts gates both on its one migrator (§14.1, ADR-118), so all three go together.
    if sorted(dropped) not in (["api", "migrator"], ["migrator", "worker"], ["api", "migrator", "worker"]):
        raise ScaffoldError(
            f"{INFRA_ONLY}: found {sorted(dropped)} for {names.lower}; §14.1's pair rule makes it "
            f"a migrator and its hosts, and this script will not remove half of one")
    return restore("\n".join(kept), newline)


def without_stress_entry(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """Each of the service's hosts out of the stress override, with the comment that opens its entry."""
    text, newline = read(repo_root, STRESS_OVERRIDE)
    key = re.compile(rf"  {re.escape(names.lower)}-(api|worker):")
    lines = text.split("\n")
    kept: list[str] = []
    dropped = False
    skipping = False
    for line in lines:
        if key.fullmatch(line) is not None:
            dropped = skipping = True
            while kept and kept[-1].startswith("  #"):
                kept.pop()
        elif skipping and (line.startswith("    ") or not line):
            continue
        else:
            skipping = False
            kept.append(line)
    if not dropped:
        plan.absent.append(f"{STRESS_OVERRIDE}: no {names.lower}-* entry")
        return None
    return restore("\n".join(kept), newline)


def without_composite_stress_keys(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """Each key the composite form's stress override gives a host of the service."""
    if not (repo_root / COMPOSITE_STRESS).is_file():
        return None
    text, newline = read(repo_root, COMPOSITE_STRESS)
    own = re.compile(rf"      Hosts__{re.escape(names.lower)}-(?:api|worker)__")
    lines = text.split("\n")
    kept = [line for line in lines if not own.match(line)]
    return restore("\n".join(kept), newline) if len(kept) < len(lines) else None


def without_holder(text: str, holder: str) -> str:
    """One indexed list of ADR-092's holders less the service, the later ones moved up: a gap is a list cut short."""
    kept: list[str] = []
    index = 0
    for line in text.split("\n"):
        found = HOLDER.search(line)
        if found is None:
            kept.append(line)
        elif found.group("holder") != holder:
            kept.append(line[:found.start("index")] + str(index) + line[found.end("index"):])
            index += 1
    return "\n".join(kept)


def without_erasure_holder(repo_root: Path, names: Names, updated: dict[str, str]) -> dict[str, str]:
    """The service out of every list of the holders an erasure request waits for, over the edits already made."""
    edits: dict[str, str] = {}
    for relative in (*HOLDER_LISTS, HELM_SMOKE):
        if not (repo_root / relative).is_file():
            continue
        text, newline = read(repo_root, relative)
        text = updated[relative].replace("\r\n", "\n") if relative in updated else text
        if relative == HELM_SMOKE:
            edited = HELM_HOLDERS.sub(
                lambda m: m[1] + ",".join(name for name in m[2].split(",") if name != names.lower) + m[3],
                text)
        else:
            edited = without_holder(text, names.lower)
        if edited != text:
            edits[relative] = restore(edited, newline)
    return edits


def without_env_block(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """The service's commented pair of §7.1 keys, and each paragraph after it that opens with the service's name."""
    relative = "deploy/compose/.env.example"
    text, newline = read(repo_root, relative)
    lines = text.split("\n")
    mine = [
        i for i, line in enumerate(lines)
        if (m := ENV_MARKER.match(line)) is not None and m.group(1) == names.pascal
    ]
    if not once(mine, f"\"# {names.pascal}'s two §7.1 keys\" block", relative, required=False, plan=plan):
        return None
    start = mine[0]
    own = re.compile(rf"# {re.escape(names.pascal)}'s? ")
    stop = next(
        (i for i in range(start + 1, len(lines))
         if lines[i] and not lines[i - 1] and not own.match(lines[i])),
        len(lines))
    rest = lines[:start] + lines[stop:]
    # Last in the file, the block leaves the blank line that separated it
    # from the one before: the scaffold's own append is "\n\n" + block.
    return restore("\n".join(rest).rstrip("\n") + "\n" if stop == len(lines) else "\n".join(rest), newline)


def without_broker_account(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """The service's broker user and its permissions entry."""
    text, newline = read(repo_root, BROKER_DEFINITIONS)
    definitions = json.loads(text)
    user = f"{names.lower}-svc"
    accounts = [entry for entry in definitions["users"] if entry["name"] == user]
    grants = [entry for entry in definitions["permissions"] if entry["user"] == user]
    found_user = once(accounts, f"broker user {user}", BROKER_DEFINITIONS, required=False, plan=plan)
    found_grant = once(grants, f"permissions entry for {user}", BROKER_DEFINITIONS, required=False, plan=plan)
    if not (found_user or found_grant):
        return None
    definitions["users"] = [entry for entry in definitions["users"] if entry["name"] != user]
    definitions["permissions"] = [entry for entry in definitions["permissions"] if entry["user"] != user]
    return restore(json.dumps(definitions, indent=2) + "\n", newline)


def without_redis_user(repo_root: Path, names: Names, plan: Plan) -> str | None:
    """The §8.1 Redis user, if the service still has one."""
    text, newline = read(repo_root, REDIS_USERS)
    lines = text.split("\n")
    prefix = f"user {names.lower}-svc "
    at = [i for i, line in enumerate(lines) if line.startswith(prefix)]
    if not once(at, f"Redis user {names.lower}-svc", REDIS_USERS, required=False, plan=plan):
        return None
    del lines[at[0]]
    # The blank line above the first user is left at the end once the last one goes.
    return restore("\n".join(lines).rstrip("\n") + "\n", newline)


def service_hosts(repo_root: Path, names: Names) -> list[str]:
    """The service's web hosts as the tree has them: §4.1 gives one an Api, a Worker or both (ADR-118)."""
    return [host for host in HOSTS if (repo_root / f"src/Services/{names.pascal}/{names.pascal}.{host}").is_dir()]


def without_host_references(repo_root: Path, names: Names, hosts: list[str], plan: Plan) -> str | None:
    """Each host's aliased reference out of the composite project, and its HostSettings line if it has one."""
    text, newline = read(repo_root, COMPOSITE_PROJECT)
    lines = text.split("\n")
    found = False
    for host in hosts:
        project = f"..\\..\\Services\\{names.pascal}\\{names.pascal}.{host}\\"
        reference = f'    <ProjectReference Include="{project}{names.pascal}.{host}.csproj" Aliases="'
        at = [i for i, line in enumerate(lines) if line.startswith(reference)]
        if once(at, f"reference to {names.pascal}.{host}", COMPOSITE_PROJECT, required=False, plan=plan):
            del lines[at[0]]
            found = True
        # A host with no appsettings.json has no such line, so its absence is not a skipped splice.
        lines = [line for line in lines if not line.startswith(f'    <HostSettings Include="{project}')]
    return restore("\n".join(lines), newline) if found else None


def without_host_rows(repo_root: Path, names: Names, hosts: list[str], plan: Plan) -> str | None:
    """Each host's alias and its row out of HostTable."""
    text, newline = read(repo_root, HOST_TABLE)
    lines = text.split("\n")
    found = False
    for host in hosts:
        alias = f"{names.pascal}{host}"
        row = f'        new("{names.lower}-{host.lower()}", {alias}::Program.Build)'
        at = [i for i, line in enumerate(lines) if line in (row, f"{row},")]
        if not once(at, f"row for {names.lower}-{host.lower()}", HOST_TABLE, required=False, plan=plan):
            continue
        found = True
        # The last row carries no comma, so the row above it gives its own up.
        if lines[at[0]] == row and lines[at[0] - 1].endswith(","):
            lines[at[0] - 1] = lines[at[0] - 1].removesuffix(",")
        del lines[at[0]]
        lines = [line for line in lines if line != f"extern alias {alias};"]
    return restore("\n".join(lines), newline) if found else None


def without_host_defaults(
    repo_root: Path,
    names: Names,
    hosts: list[str],
    plan: Plan,
    ports: set[int],
) -> str | None:
    """Each host's subtree out of composite.json, its ports collected for the files that restate them."""
    text, newline = read(repo_root, COMPOSITE_DEFAULTS)
    lines = text.split("\n")
    found = False
    for host in hosts:
        key = f"{names.lower}-{host.lower()}"
        at = [i for i, line in enumerate(lines) if line == HOST_OPEN.format(host=key)]
        if not once(at, f"`{key}` subtree", COMPOSITE_DEFAULTS, required=False, plan=plan):
            continue
        end = next((i for i in range(at[0], len(lines)) if lines[i] in (HOST_CLOSE, f"{HOST_CLOSE},")), None)
        if end is None:
            raise ScaffoldError(f"{COMPOSITE_DEFAULTS}: the `{key}` subtree is not closed at its own indent")
        found = True
        ports.update(int(port) for port in ENDPOINT_PORT.findall("\n".join(lines[at[0]:end])))
        # The last subtree carries no comma, so the one above it gives its own up.
        if lines[end] == HOST_CLOSE:
            if lines[at[0] - 1] != f"{HOST_CLOSE},":
                raise ScaffoldError(
                    f"{COMPOSITE_DEFAULTS}: `{key}` is the last subtree and the line above it does not close "
                    f"another, so this script cannot tell which comma goes with it")
            lines[at[0] - 1] = HOST_CLOSE
        del lines[at[0]:end + 1]
    return restore("\n".join(without_hops(lines, ports)), newline) if found else None


def without_hops(lines: list[str], ports: set[int]) -> list[str]:
    """The defaults less each client of a caller's that dials one of these ports (§9.7)."""
    kept: list[str] = []
    for line in lines:
        if (hop := HOP.match(line)) is None or int(hop["port"]) not in ports:
            kept.append(line)
        elif not hop["comma"]:
            # The last client carries no comma, so the one above it gives its own up.
            kept[-1] = kept[-1].removesuffix(",")
    return kept


def without_host_closure(repo_root: Path, names: Names, plan: Plan, ports: set[int]) -> str | None:
    """The service's project files out of the composite image's restore layer, and its ports off EXPOSE."""
    text, newline = read(repo_root, COMPOSITE_DOCKERFILE)
    copy = f"COPY src/Services/{names.pascal}/"
    lines = text.split("\n")
    kept = [line for line in lines if not line.startswith(copy)]
    if len(kept) == len(lines):
        plan.absent.append(f"{COMPOSITE_DOCKERFILE}: no {copy.strip()} lines")
        return None
    return restore(
        "\n".join(
            "EXPOSE " + " ".join(port for port in line.split()[1:] if int(port) not in ports)
            if EXPOSE.fullmatch(line) else line
            for line in kept),
        newline)


def without_composite_block(
    repo_root: Path,
    names: Names,
    hosts: list[str],
    plan: Plan,
    ports: set[int],
) -> str | None:
    """Every service the composite file extends from the unit, and each host's keys, port and waits.

    A simulator goes with the migrator: the unit both are extended from is deleted (§14.1's pair rule).
    """
    text, newline = read(repo_root, COMPOSITE_COMPOSE)
    lines = text.split("\n")
    extended = f"    extends: {{ file: services/{names.lower}.yml, service: "
    found = False

    start, end = service_block(lines, COMPOSITE_SERVICE, COMPOSITE_COMPOSE)
    for host in hosts:
        prefix = f"      {HOST_PREFIX.format(host=f'{names.lower}-{host.lower()}')}"
        keys = [i for i in range(start, end) if lines[i].startswith(prefix)]
        if not keys:
            plan.absent.append(f"{COMPOSITE_COMPOSE}: no {prefix.strip()} keys")
            continue
        found = True
        # The comment above a host's first key is that host's, as the scaffold writes it.
        first = keys[0]
        while lines[first - 1].startswith("      #"):
            first -= 1
        gone = {*range(first, keys[0]), *keys}
        lines = [line for i, line in enumerate(lines) if i not in gone]
        end -= len(gone)

    services = [lines[i - 1] for i in range(1, start) if lines[i].startswith(extended)]
    if services:
        found = True
    else:
        plan.absent.append(f"{COMPOSITE_COMPOSE}: no service extended from services/{names.lower}.yml")
    published = {f'      - "127.0.0.1:{port}:{port}"' for port in ports}
    waits = tuple(f"    {key} {{ condition: " for key in services)
    kept: list[str] = []
    skipping = False
    for line in lines:
        if line in services:
            skipping = True
        elif skipping and line.startswith("    "):
            continue
        else:
            skipping = False
            if line not in published and not (waits and line.startswith(waits)):
                kept.append(line)
    return restore("\n".join(kept), newline) if found else None


def without_composite_host(repo_root: Path, names: Names, plan: Plan) -> dict[str, str]:
    """The service out of ADR-226's composite form, where the tree has one."""
    if not (repo_root / COMPOSITE_ROOT).is_dir():
        return {}
    for relative in COMPOSITE_FILES:
        if not (repo_root / relative).is_file():
            raise ScaffoldError(
                f"{relative} is missing beside {COMPOSITE_ROOT}; the composite form is its files together (ADR-226)")
    hosts = service_hosts(repo_root, names)
    ports: set[int] = set()
    # The defaults first: the Dockerfile and the Compose file restate the ports they give.
    edits = {
        COMPOSITE_DEFAULTS: without_host_defaults(repo_root, names, hosts, plan, ports),
        COMPOSITE_PROJECT: without_host_references(repo_root, names, hosts, plan),
        HOST_TABLE: without_host_rows(repo_root, names, hosts, plan),
        COMPOSITE_DOCKERFILE: without_host_closure(repo_root, names, plan, ports),
        COMPOSITE_COMPOSE: without_composite_block(repo_root, names, hosts, plan, ports),
    }
    return {relative: text for relative, text in edits.items() if text is not None}


def lead(lines: list[str], index: int) -> int:
    """Back over the two blank lines the scaffold writes above a heading."""
    start = index
    while start > 0 and index - start < 2 and lines[start - 1] == "":
        start -= 1
    return start


def block_end(lines: list[str], heading: int) -> int:
    """Past the block's last entry: the preamble, a blank line, then entries up to the next blank."""
    index = heading
    while index < len(lines) and lines[index] != "":
        index += 1
    index += 1
    while index < len(lines) and lines[index] != "":
        index += 1
    return min(index, len(lines))


def without_allowed_entries(
    repo_root: Path,
    names: Names,
    shared: Sequence[str] = (),
) -> dict[str, str]:
    """Each allow-list file with the service's block and entries out of it.

    The scaffold's headed block goes, but for its entries for a file that stays: `without_stale_entries` settles those.
    Entries for the service's own trees and what is `shared`, a file or a directory, go; a comment above one stays.
    """
    owned = (
        f"src/Services/{names.pascal}/",
        f"tests/{names.pascal}.",
        compose_unit(names),
        *(f"{path}/" for path in shared)
    )

    def stands(line: str) -> bool:
        path = line.split("|")[0].strip()
        return (
            bool(path) and not path.startswith(("#", *owned)) and path not in shared and (repo_root / path).is_file()
        )

    written: dict[str, str] = {}
    directory = repo_root / SCAN_ALLOW_LIST
    for source in sorted(directory.glob("*.txt")) if directory.is_dir() else []:
        relative = f"{SCAN_ALLOW_LIST}/{source.name}"
        text, newline = read(repo_root, relative)
        lines = text.split("\n")

        headings = [i for i, line in enumerate(lines) if RENDERED_HEADING.fullmatch(line)]
        for at in reversed(headings):
            if RENDERED_HEADING.fullmatch(lines[at]).group(1) != names.pascal:
                continue
            end = block_end(lines, at)
            lines = lines[:lead(lines, at)] + [line for line in lines[at:end] if stands(line)] + lines[end:]
            headings = [i for i, line in enumerate(lines) if RENDERED_HEADING.fullmatch(line)]

        lines = [
            line for line in lines
            if line.startswith("#") or not line.strip()
            or not ((path := line.split("|")[0].strip()).startswith(owned) or path in shared)
        ]
        edited = restore("\n".join(lines), newline)
        if edited != restore(text, newline):
            written[relative] = edited
    return written


def without_stale_entries(repo_root: Path, updated: dict[str, str]) -> dict[str, str]:
    """The allow-list less each entry for a literal these edits take out of a shared file.

    §15.1's scan refuses an entry that matches nothing, so one left behind would turn it red.
    """
    gate = load_scan_gate(repo_root)
    if gate is None:
        return {}

    def keys(relative: str, text: str) -> set[tuple[str, str, str]]:
        return {finding.key() for finding in gate.scan_text(relative, text, gate.RULES)}

    stale: set[tuple[str, str, str]] = set()
    for relative, text in updated.items():
        if (repo_root / relative).is_file() and not relative.startswith(f"{SCAN_ALLOW_LIST}/"):
            stale |= keys(relative, read(repo_root, relative)[0]) - keys(relative, text.replace("\r\n", "\n"))
    edits: dict[str, str] = {}
    for source in sorted((repo_root / SCAN_ALLOW_LIST).glob("*.txt")) if stale else []:
        relative = f"{SCAN_ALLOW_LIST}/{source.name}"
        text, newline = read(repo_root, relative)
        lines = updated.get(relative, text).replace("\r\n", "\n").split("\n")
        kept = [
            line for line in lines
            if line.startswith("#") or tuple(part.strip() for part in line.split("|")[:3]) not in stale
        ]
        if kept != lines:
            edits[relative] = restore("\n".join(kept), newline)
    return edits


def keep_template(repo_root: Path, rendered: Plan) -> None:
    """What the scaffold renders from, kept where it looks once Catalog is gone (ADR-446)."""
    kept = freeze(repo_root)
    rendered.updated.update(kept)
    if (entries := allowed(repo_root, kept)) is not None:
        relative, lines = entries
        text, newline = read(repo_root, relative)
        text = rendered.updated.get(relative, text).replace("\r\n", "\n")
        rendered.updated[relative] = restore("\n".join([text.rstrip("\n"), "", "", *lines, ""]), newline)


def plan(repo_root: Path, name: str) -> Plan:
    """Everything the run would change, validated. Nothing is changed here."""
    if not NAME.fullmatch(name):
        raise ScaffoldError(f"'{name}' is not a PascalCase service name")
    services = repo_root / "src" / "Services"
    if name not in ({path.name for path in services.iterdir() if path.is_dir()} if services.is_dir() else set()):
        raise ScaffoldError(f"src/Services/{name} does not exist; there is no such service to remove")

    names = Names(name)
    rendered = Plan()
    roots = service_roots(repo_root, names)
    unit = compose_unit(names)

    rendered.updated[SLNX] = without_solution_entries(repo_root, names, rendered)
    rendered.updated[COMPOSE_INDEX] = without_compose_include(repo_root, names, rendered)
    for relative, edit in (
        (INFRA_ONLY, without_infra_only_pair),
        (STRESS_OVERRIDE, without_stress_entry),
        (COMPOSITE_STRESS, without_composite_stress_keys),
        ("deploy/compose/.env.example", without_env_block),
        (BROKER_DEFINITIONS, without_broker_account),
        (REDIS_USERS, without_redis_user),
    ):
        if (text := edit(repo_root, names, rendered)) is not None:
            rendered.updated[relative] = text
    rendered.updated.update(without_composite_host(repo_root, names, rendered))

    rendered.deleted = [*roots, *([unit] if (repo_root / unit).exists() else [])]
    if [path.name for path in services.iterdir() if path.is_dir()] == [name]:
        # Git keeps no empty directory, and the composite image and several suites read this one.
        rendered.updated["src/Services/.gitkeep"] = ""
    part = bff_part(repo_root, names)
    part.extend(designers_of(repo_root, part))
    tools = tools_of(repo_root, names)
    idle = holds_the_last(repo_root, part, PRESENTS)
    rendered.moved, links, unlinked = without_owner(repo_root, names, rendered.deleted, CALLERS if part else ())
    rendered.updated.update(links)
    for source, to in rendered.moved.items():
        rendered.updated[to] = restore(*read(repo_root, source))
    parties, simulators = without_simulators(repo_root, names, rendered.updated, rendered.deleted)
    rendered.updated.update(parties)
    rendered.updated.update(without_routes(repo_root, names, unit, rendered.updated))
    rendered.updated.update(without_realm(
        repo_root,
        names,
        [*rendered.deleted, *part],
        rendered.updated,
        frozenset({CLIENT} if idle else ())))
    rendered.updated.update(without_recipes(repo_root, names, rendered.updated))
    rendered.updated.update(without_bff_part(repo_root, names, part, rendered.updated))
    rendered.updated.update(without_entities(repo_root, part))
    rendered.updated.update(without_heard(repo_root, part, rendered.updated))
    rendered.updated.update(without_tools(repo_root, tools, rendered.updated))
    alerts, procedures = without_alerts(repo_root, names, [*rendered.deleted, *part])
    rendered.updated.update(alerts)
    rendered.updated.update(without_messages(repo_root, names, part))
    offer, broker = without_broker_offer(repo_root, names)
    rendered.updated.update(offer)
    journeys, runs = without_load_runs(repo_root, names, rendered.updated)
    rendered.updated.update(journeys)
    deployment, charts = without_charts(repo_root, names)
    rendered.updated.update(deployment)
    rendered.updated.update(without_consume(repo_root, part))
    for capability, gone in ((GRANT, idle), (STORE, holds_the_last(repo_root, part, SIGNS))):
        if gone:
            rendered.updated.update(without_capability(repo_root, names, capability, rendered.updated))
    updated, shared = without_service(
        repo_root,
        names,
        [*rendered.deleted, *simulators, *charts, *tools],
        rendered.moved)
    rendered.updated.update(updated)
    rendered.updated.update(without_ci(
        repo_root,
        names,
        [*rendered.deleted, *simulators, *shared],
        lost_stages(repo_root, parties)))
    if name != "Privacy":
        rendered.updated.update(without_erasure_holder(repo_root, names, rendered.updated))
    rendered.updated.update(without_allowed_entries(
        repo_root,
        names,
        [*shared, *part, *tools, *simulators, *procedures, *runs, *charts, *broker]))
    rendered.updated.update(without_stale_entries(repo_root, rendered.updated))
    rendered.updated.update(without_map(repo_root, names))
    if name == TEMPLATE:
        keep_template(repo_root, rendered)
    rendered.deleted.extend(
        [*shared, *part, *tools, *simulators, *unlinked, *procedures, *runs, *charts, *broker])
    rendered.deleted.extend(without_contracts(repo_root, names, rendered.deleted, rendered.updated))
    # Two parts may name one path, as the alerts do a scenario of the game days that go whole.
    whole = set(rendered.deleted)
    rendered.deleted = [
        path for path in dict.fromkeys(rendered.deleted)
        if whole.isdisjoint(parent.as_posix() for parent in PurePosixPath(path).parents)]
    return rendered


def apply(repo_root: Path, rendered: Plan) -> None:
    """Make the change. Validation was the plan's; an I/O failure here is not rolled back.

    A directory left empty goes too: git keeps none, so a gate run here meets what a clone of the result would.
    """
    for relative, text in rendered.updated.items():
        (repo_root / relative).parent.mkdir(parents=True, exist_ok=True)
        with (repo_root / relative).open("w", encoding="utf-8", newline="") as handle:
            handle.write(text)
    for relative in rendered.deleted:
        target = repo_root / relative
        if target.is_dir():
            shutil.rmtree(target)
        else:
            target.unlink()
        for parent in target.relative_to(repo_root).parents[:-1]:
            if any((repo_root / parent).iterdir()):
                break
            (repo_root / parent).rmdir()


def plan_every(
    repo_root: Path,
    unread: list[str],
    unsearched: dict[str, int],
) -> tuple[dict[str, Plan], dict[str, list[int]]]:
    """Each service's plan, in the order to apply them, and what still names one of them after the last.

    A plan reads the tree the one before it left, so they are made in a copy, and a refusal of any leaves the
    tree itself as it was.
    """
    services = service_names(repo_root) if (repo_root / "src" / "Services").is_dir() else []
    if not services:
        raise ScaffoldError("src/Services holds no service to remove")

    def skipped(directory: str, entries: list[str]) -> list[str]:
        here = Path(directory).relative_to(repo_root).as_posix()
        return [e for e in entries if e in SKIP_DIRS or (e if here == "." else f"{here}/{e}") in SKIP_PATHS]

    with tempfile.TemporaryDirectory(prefix="remove-service-") as directory:
        copy = Path(directory) / "tree"
        try:
            shutil.copytree(repo_root, copy, ignore=skipped)
        except shutil.Error as error:
            # Refused, not skipped: a plan would take a file the copy lacks for one the tree never had.
            files = ", ".join(Path(source).relative_to(repo_root).as_posix() for source, _, _ in error.args[0])
            raise ScaffoldError(f"could not read {files}; every removal is planned in a copy of the tree") from error
        plans = {}
        for name in services:
            plans[name] = plan(copy, name)
            apply(copy, plans[name])
        return plans, mentions(copy, [Names(name) for name in services], Plan(), unread, unsearched)


def naming(needle: re.Pattern[str], body: str) -> list[int]:
    """The numbers of the lines the needle is in."""
    return [n for n, line in enumerate(body.splitlines(), start=1) if needle.search(line)]


def mentions(
    repo_root: Path,
    services: list[Names],
    rendered: Plan,
    unread: list[str],
    unsearched: dict[str, int],
) -> dict[str, list[int]]:
    """Files still naming one of the services once the plan is applied, with their line numbers.

    An unreadable file goes in `unread`; one too large or not UTF-8 is counted in
    `unsearched`, so an empty result is not read as complete.
    """
    tokens = [token for names in services for token in (names.pascal, names.lower, names.upper)]
    needle = re.compile("|".join(map(re.escape, tokens)))
    doomed = tuple(f"{path}/" for path in rendered.deleted)
    if TEMPLATE in [names.pascal for names in services]:
        # Every kept file names it, on purpose.
        doomed = (*doomed, f"{FROZEN}/")
    found: dict[str, list[int]] = {}
    for current, directories, files in os.walk(repo_root):
        here = Path(current).relative_to(repo_root).as_posix()
        directories[:] = sorted(
            d for d in directories
            if d not in SKIP_DIRS and (d if here == "." else f"{here}/{d}") not in SKIP_PATHS)
        for filename in sorted(files):
            relative = filename if here == "." else f"{here}/{filename}"
            if relative in rendered.deleted or relative.startswith(doomed):
                continue
            if relative in rendered.updated:
                body = rendered.updated[relative]
            else:
                path = repo_root / relative
                try:
                    if path.stat().st_size > MAX_MENTION_BYTES:
                        unsearched["too large"] = unsearched.get("too large", 0) + 1
                        continue
                    body = path.read_bytes().decode("utf-8")
                except UnicodeDecodeError:
                    unsearched["not UTF-8"] = unsearched.get("not UTF-8", 0) + 1
                    continue
                except OSError:
                    unread.append(relative)
                    continue
            if hits := naming(needle, body):
                found[relative] = hits
    # A dry run's tree does not hold a moved file yet, and the real run's does.
    for relative in rendered.moved.values():
        if hits := naming(needle, rendered.updated[relative]):
            found[relative] = hits
    return found


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="remove_service.py",
        description="Remove a service: the mirror of tools/new-service (ADR-062).",
    )
    parser.add_argument("name", nargs="?", help="the service, PascalCase, as it is under src/Services")
    parser.add_argument("--all", action="store_true", dest="every", help="remove every service there is, in one run")
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="print what would be deleted, edited and still mentioned, and change nothing")
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parents[2],
        help="the repository root (default: inferred from this script's location)")
    args = parser.parse_args(argv)
    if args.every == bool(args.name):
        parser.error("give one service's name, or --all")

    unread: list[str] = []
    unsearched: dict[str, int] = {}
    try:
        not_on_purpose(args.repo_root, [])  # A list that cannot be read is refused before anything is written.
        if args.every:
            plans, left = plan_every(args.repo_root, unread, unsearched)
        else:
            plans = {args.name: plan(args.repo_root, args.name)}
            # Read over the plan's own texts, so a dry run names what the real run leaves.
            left = mentions(args.repo_root, [Names(args.name)], plans[args.name], unread, unsearched)
        if not args.dry_run:
            for rendered in plans.values():
                apply(args.repo_root, rendered)
    except ScaffoldError as error:
        print(f"remove_service.py: {error}", file=sys.stderr)
        return 1

    verb = "would delete" if args.dry_run else "deleted"
    for name, rendered in plans.items():
        print(f"{name}: {verb} {len(rendered.deleted)} paths and edit {len(rendered.updated)} shared files.")
        for relative in rendered.deleted:
            print(f"  {relative}")
        for source, to in rendered.moved.items():
            print(f"  {'would keep' if args.dry_run else 'kept'} {source}, which a remaining project compiles, as {to}")
        for note in rendered.absent:
            print(f"  skipped: {note}")

    removed = " or ".join(plans) if len(plans) < 3 else "one of them"
    for relative in unread:
        print(f"  could not read {relative}; it may still name {removed}")
    open_files = not_on_purpose(args.repo_root, left)
    if len(open_files) < len(left):
        print(f"{len(left) - len(open_files)} files name {removed} on purpose, as {ON_PURPOSE.name} says.")
    if open_files:
        print(f"Still naming {removed} in {len(open_files)} files, yours to decide:")
        for relative in sorted(open_files):
            lines = left[relative]
            shown = ", ".join(str(n) for n in lines[:5]) + (", ..." if len(lines) > 5 else "")
            print(f"  {relative}: {len(lines)} line(s), at {shown}")
    if unsearched:
        counts = ", ".join(f"{count} {reason}" for reason, count in sorted(unsearched.items()))
        print(f"Not searched, so the list is not complete: {counts} "
              f"(a file is skipped over {MAX_MENTION_BYTES} bytes or when it is not UTF-8).")
    if not left and not unread:
        print(f"Nothing else names {removed}" + (" in the files it searched." if unsearched else "."))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
