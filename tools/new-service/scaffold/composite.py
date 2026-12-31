"""The rendered host's place in ADR-226's composite host, the form that runs every host from one table.
`HostTableTests` in `tests/Platform.Composite.Tests` owns what a host there needs, and each edit here answers
one of its tests. Each is placed by lines that must be there once: the template's own where what is written is
that line renamed, as `update_infra_only` in `render` does it, and otherwise the lines it goes beside (ADR-240).
"""

from __future__ import annotations

import re
from pathlib import Path

from . import API_HOST, TEMPLATE, Names, ScaffoldError, read, require_once, restore
from .render import COMPOSE_DIR, COMPOSE_UNITS, HOST_IP, LOOPBACK, compose_included, compose_unit
from .template import frozen

COMPOSITE_ROOT = "src/Composite/Platform.Composite"
COMPOSITE_PROJECT = f"{COMPOSITE_ROOT}/Platform.Composite.csproj"
HOST_TABLE = f"{COMPOSITE_ROOT}/HostTable.cs"
COMPOSITE_DEFAULTS = f"{COMPOSITE_ROOT}/composite.json"
COMPOSITE_DOCKERFILE = f"{COMPOSITE_ROOT}/Dockerfile"
COMPOSITE_COMPOSE = f"{COMPOSE_DIR}/docker-compose.composite.yml"
COMPOSITE_FILES = (COMPOSITE_PROJECT, HOST_TABLE, COMPOSITE_DEFAULTS, COMPOSITE_DOCKERFILE, COMPOSITE_COMPOSE)

# The table's last row. The gateway fronts every host, so a host is ready before it, and a rendered unit waits
# on no host and has none waiting on it, which leaves HostTable's start order no other place to ask for.
LAST_ROW = '        new("gateway", GatewayApi::Program.Build)\n    ];\n'

HOST_REFERENCE = re.compile(r'^    <ProjectReference Include="\.\.\\\.\.\\Services\\([^"]+)" Aliases="\w+" />$')
ALIASED_REFERENCE = re.compile(r'^    <ProjectReference Include="[^"]+" Aliases="\w+" />$')
EXTERN_ALIAS = re.compile(r"^extern alias (\w+);$")
PROJECT_COPY = re.compile(r"^COPY src/Services/(\S+\.csproj) \S+/$")
SHARED_PROJECT_COPY = re.compile(r"^COPY src/BuildingBlocks/\S+\.csproj \S+/$")
EXPOSE = re.compile(r"^EXPOSE( \d+)+$")

# composite.json holds comments, so it is edited as text: a host's subtree opens and closes at this indent.
HOST_OPEN = '    "{host}": {{'
HOST_CLOSE = "    }"
DEFAULTS_TAIL = "\n  }\n}\n"
ENDPOINT_PORT = re.compile(rf'"Url": "http://{HOST_IP}:(\d+)"')
WORKER_PORT = re.compile(rf'"Health": {{ "Url": "http://{HOST_IP}:(\d+)" }}')
# Where a worker's ports start in a tree that has none: above the block §14.1's first APIs take.
FIRST_WORKER_PORT = 5107
WORKER_SUBTREE = re.compile(r'^    "[a-z0-9-]+-worker": \{', re.MULTILINE)

# The `composite` service's lines in its Compose file, each at the indent the file gives it.
COMPOSITE_SERVICE = "  composite:"
ENVIRONMENT_ENTRY = re.compile(r"^      ([A-Za-z0-9_-]+): (.+)$")
HOST_PREFIX = "Hosts__{host}__"
ENVIRONMENT_KEY = "    environment:"
PORTS_KEY = "    ports:"
DEPENDS_KEY = "    depends_on:"


def host_key(names: Names) -> str:
    """The host's Compose service name, which is its row's name and its subtree's (§14.1)."""
    return f"{names.lower}-{names.host.lower()}"


def template_line(repo_root: Path, text: str, line: str, where: str) -> str:
    """The template's own line in a shared file, required once while Catalog is there; what is written is this, renamed."""
    if not frozen(repo_root):
        require_once(text, line, where)
    return line


def insert_sorted(lines: list[str], entry: str, pattern: re.Pattern[str], where: str) -> None:
    """One line into the run of lines a pattern matches, before the first that sorts after it.

    With no service left the run is empty, and the line goes after the edge hosts' references.
    """
    run = [(i, m.group(1)) for i, line in enumerate(lines) if (m := pattern.fullmatch(line))]
    key = pattern.fullmatch(entry).group(1)
    if any(existing == key for _, existing in run):
        raise ScaffoldError(f"{where} already holds `{entry.strip()}`")
    if not run:
        run = [(i, "") for i, line in enumerate(lines) if ALIASED_REFERENCE.fullmatch(line)]
        if not run:
            raise ScaffoldError(f"{where} has no line to place `{entry.strip()}` beside")
    at = next((i for i, existing in run if existing > key), run[-1][0] + 1)
    lines.insert(at, entry)


def update_project(repo_root: Path, names: Names, created: dict[str, str]) -> str:
    """The aliased reference `HostTable`'s row is spelt through."""
    # A HostSettings line carries a host's own endpoints, each owed a port in composite.json that this
    # script was never shown how to allot (`Every_row_listens_on_ports_of_its_own_in_the_defaults`).
    settings = f"src/Services/{names.pascal}/{names.pascal}.{names.host}/appsettings.json"
    if settings in created:
        raise ScaffoldError(
            f"{settings}: the render ships an appsettings.json, which {COMPOSITE_PROJECT} carries as a "
            f"HostSettings line and whose every endpoint {COMPOSITE_DEFAULTS} gives a port of its own. "
            f"Teach tools/new-service/scaffold/composite.py both before rendering it.")

    text, newline = read(repo_root, COMPOSITE_PROJECT)
    reference = template_line(
        repo_root,
        text,
        f'    <ProjectReference Include="..\\..\\Services\\{TEMPLATE}\\{TEMPLATE}.{API_HOST}\\'
        f'{TEMPLATE}.{API_HOST}.csproj" Aliases="{TEMPLATE}{API_HOST}" />',
        COMPOSITE_PROJECT)
    lines = text.split("\n")
    insert_sorted(lines, names.rename(reference), HOST_REFERENCE, COMPOSITE_PROJECT)
    return restore("\n".join(lines), newline)


def update_host_table(repo_root: Path, names: Names) -> str:
    """The alias and the row, ahead of the gateway's."""
    text, newline = read(repo_root, HOST_TABLE)
    alias = template_line(repo_root, text, f"extern alias {TEMPLATE}{API_HOST};", HOST_TABLE)
    row = template_line(
        repo_root,
        text,
        f'        new("{TEMPLATE.lower()}-{API_HOST.lower()}", {TEMPLATE}{API_HOST}::Program.Build),\n',
        HOST_TABLE)
    require_once(text, LAST_ROW, HOST_TABLE)

    text = text.replace(LAST_ROW, names.rename(row) + LAST_ROW)
    lines = text.split("\n")
    insert_sorted(lines, names.rename(alias), EXTERN_ALIAS, HOST_TABLE)
    return restore("\n".join(lines), newline)


def published_ports(repo_root: Path) -> set[int]:
    """Every host port a unit the index includes publishes."""
    taken: set[int] = set()
    for _, entry in compose_included(repo_root):
        included, _ = read(repo_root, f"{COMPOSE_DIR}/{entry}")
        taken.update(int(port) for port in re.findall(rf'"(?:{HOST_IP}:)?(\d+):\d+"', included))
    return taken


def update_defaults(repo_root: Path, names: Names, port: int | None) -> str:
    """The host's endpoint under `Hosts`, on a port of its own: for an API, the one its unit publishes.

    A worker publishes none and is refused `--port`, so its port is this file's own, as the workers already
    there have theirs: the first above the highest of them that no endpoint here and no unit takes.
    """
    text, newline = read(repo_root, COMPOSITE_DEFAULTS)
    host = host_key(names)
    if HOST_OPEN.format(host=host) in text:
        raise ScaffoldError(f"{COMPOSITE_DEFAULTS} already holds a `{host}` subtree")
    if not text.endswith(f"\n{HOST_CLOSE}{DEFAULTS_TAIL}"):
        raise ScaffoldError(
            f"{COMPOSITE_DEFAULTS} does not end with the last host's subtree closing `Hosts`. The file has "
            f"moved; reconcile tools/new-service with it.")

    taken = {int(found) for found in ENDPOINT_PORT.findall(text)}
    if port is None:
        workers = [int(found) for found in WORKER_PORT.findall(text)]
        if not workers and WORKER_SUBTREE.search(text):
            raise ScaffoldError(
                f"{COMPOSITE_DEFAULTS} holds a worker and gives none a `Health` endpoint this script reads, so "
                f"there is no port to allot this one beside")
        taken |= published_ports(repo_root)
        after = max(workers, default=FIRST_WORKER_PORT - 1) + 1
        port = next(candidate for candidate in range(after, 65536) if candidate not in taken)
        endpoint = "Health"
    else:
        if port in taken:
            raise ScaffoldError(
                f"port {port} is already an endpoint's in {COMPOSITE_DEFAULTS}, where every host listens "
                f"in one process (ADR-226)")
        endpoint = "Rest"

    subtree = (
        f'{HOST_OPEN.format(host=host)}\n'
        f'      "Kestrel": {{ "Endpoints": {{ "{endpoint}": {{ "Url": "http://0.0.0.0:{port}" }} }} }}\n'
        f'{HOST_CLOSE}'
    )
    return restore(f"{text.removesuffix(DEFAULTS_TAIL)},\n{subtree}{DEFAULTS_TAIL}", newline)


def update_dockerfile(repo_root: Path, names: Names, port: int | None) -> str:
    """The host's closure in the restore layer, and the port its unit publishes."""
    text, newline = read(repo_root, COMPOSITE_DOCKERFILE)
    layers = ("Application", "Infrastructure", API_HOST) if names.pure_consumer else (
        "Domain",
        "Application",
        "Infrastructure",
        API_HOST)
    copies = [
        template_line(
            repo_root,
            text,
            f"COPY src/Services/{TEMPLATE}/{TEMPLATE}.{layer}/{TEMPLATE}.{layer}.csproj "
            f"src/Services/{TEMPLATE}/{TEMPLATE}.{layer}/",
            COMPOSITE_DOCKERFILE)
        for layer in layers
    ]
    lines = text.split("\n")

    run = [(i, m.group(1)) for i, line in enumerate(lines) if (m := PROJECT_COPY.fullmatch(line))]
    if any(path.startswith(f"{names.pascal}/") for _, path in run):
        raise ScaffoldError(f"{COMPOSITE_DOCKERFILE} already copies src/Services/{names.pascal}/ project files")
    if not run:
        run = [(i, "") for i, line in enumerate(lines) if SHARED_PROJECT_COPY.fullmatch(line)]
        if not run:
            raise ScaffoldError(f"{COMPOSITE_DOCKERFILE} copies no project file to place {names.pascal}'s after")
    at = next((i for i, path in run if path.split("/")[0] > names.pascal), run[-1][0] + 1)
    lines[at:at] = [names.rename(copy) for copy in copies]

    if port is not None:
        exposed = [i for i, line in enumerate(lines) if EXPOSE.fullmatch(line)]
        if len(exposed) != 1:
            raise ScaffoldError(
                f"{COMPOSITE_DOCKERFILE}: expected exactly one EXPOSE line of ports, found {len(exposed)}")
        ports = sorted({*(int(found) for found in lines[exposed[0]].split()[1:]), port})
        lines[exposed[0]] = "EXPOSE " + " ".join(str(found) for found in ports)
    return restore("\n".join(lines), newline)


def service_block(lines: list[str], key: str, where: str) -> tuple[int, int]:
    """A Compose service's lines, from its key to the next line at its indent or above."""
    starts = [i for i, line in enumerate(lines) if line == key]
    if len(starts) != 1:
        raise ScaffoldError(
            f"{where}: expected exactly one `{key.strip()}` service, found {len(starts)}. The file has "
            f"moved; reconcile tools/new-service with it.")
    end = next(
        (i for i in range(starts[0] + 1, len(lines)) if lines[i].strip() and not lines[i].startswith("    ")),
        len(lines))
    return starts[0], end


def mapping(lines: list[str], key: str, start: int, end: int, where: str) -> tuple[int, int]:
    """One of a service's mappings: its first entry's line, and the line past its last, a level inside its key."""
    at = [i for i in range(start, end) if lines[i] == key]
    if len(at) != 1:
        raise ScaffoldError(f"{where}: expected exactly one `{key.strip()}` under its service, found {len(at)}")
    return at[0] + 1, next((i for i in range(at[0] + 1, end) if not lines[i].startswith("      ")), end)


def environment(lines: list[str], start: int, end: int, where: str) -> list[tuple[str, str]]:
    """The keys and values of a service's `environment:`, comments aside."""
    first, last = mapping(lines, ENVIRONMENT_KEY, start, end, where)
    return [
        (entry.group(1), entry.group(2))
        for line in lines[first:last]
        if (entry := ENVIRONMENT_ENTRY.fullmatch(line)) is not None
    ]


def update_compose(repo_root: Path, names: Names, port: int | None, unit: str) -> str:
    """The migrator by reference, then the host's environment, published port and wait, in the one service.

    The environment is read off the unit just rendered, so the two forms cannot disagree: a key the
    composite sets for every host with the unit's value is left to it, and the rest go under the host's name.
    """
    text, newline = read(repo_root, COMPOSITE_COMPOSE)
    host = host_key(names)
    prefix = HOST_PREFIX.format(host=host)
    migrator = template_line(
        repo_root,
        text,
        f"  {TEMPLATE.lower()}-migrator:\n"
        f"    extends: {{ file: {COMPOSE_UNITS}/{TEMPLATE.lower()}.yml, service: {TEMPLATE.lower()}-migrator }}\n"
        f"    depends_on:\n"
        f"      sql: {{ condition: service_healthy }}\n",
        COMPOSITE_COMPOSE)
    wait = template_line(
        repo_root,
        text,
        f"      {TEMPLATE.lower()}-migrator: {{ condition: service_completed_successfully }}\n",
        COMPOSITE_COMPOSE)
    if f"      {prefix}" in text or names.rename(migrator) in text:
        raise ScaffoldError(f"{COMPOSITE_COMPOSE} already carries {host} or its migrator")

    lines = text.split("\n")
    start, end = service_block(lines, COMPOSITE_SERVICE, COMPOSITE_COMPOSE)

    # Bottom up, so no insertion moves a line a later one is placed by.
    lines.insert(mapping(lines, DEPENDS_KEY, start, end, COMPOSITE_COMPOSE)[1], names.rename(wait).rstrip("\n"))
    if port is not None:
        lines.insert(mapping(lines, PORTS_KEY, start, end, COMPOSITE_COMPOSE)[1], f'      - "{LOOPBACK}:{port}:{port}"')

    rendered = unit.replace("\r\n", "\n").split("\n")
    shared = dict(environment(lines, start, end, COMPOSITE_COMPOSE))
    own = [
        f"      {prefix}{key}: {value}"
        for key, value in environment(
            rendered,
            *service_block(rendered, f"  {host}:", compose_unit(names)),
            compose_unit(names))
        if shared.get(key) != value
    ]
    if not own:
        raise ScaffoldError(
            f"{compose_unit(names)} gives {host} no environment of its own, so {COMPOSITE_COMPOSE} would "
            f"set it no key and HostTableTests asks for one")
    # Ahead of the gateway's block, as its row is in HostTable, comment and all.
    gateway = [i for i in range(start, end) if lines[i].startswith(f"      {HOST_PREFIX.format(host='gateway')}")]
    if not gateway:
        raise ScaffoldError(
            f"{COMPOSITE_COMPOSE} sets the gateway no key to place {host}'s ahead of. The file has moved; "
            f"reconcile tools/new-service with it.")
    at = gateway[0]
    while lines[at - 1].startswith("      #"):
        at -= 1
    lines[at:at] = [f"      # {names.pascal}, as {COMPOSE_UNITS}/{names.lower}.yml gives it (ADR-036).", *own]

    # The migrators and simulators end at the blank line above the `composite` service's comment.
    at = start
    while lines[at - 1].startswith("  #"):
        at -= 1
    if lines[at - 1] != "":
        raise ScaffoldError(
            f"{COMPOSITE_COMPOSE}: no blank line closes the services above `{COMPOSITE_SERVICE.strip()}`. "
            f"The file has moved; reconcile tools/new-service with it.")
    lines[at - 1:at - 1] = names.rename(migrator).rstrip("\n").split("\n")
    return restore("\n".join(lines), newline)


def update_composite(repo_root: Path, names: Names, port: int | None, created: dict[str, str]) -> dict[str, str]:
    """Every file of the composite form with the rendered host in it, or nothing where there is no such form.

    ADR-226 makes the composite host an option, so a tree without its project has nothing to join. A tree
    with the project and without one of its files is refused.
    """
    if not (repo_root / COMPOSITE_ROOT).is_dir():
        return {}
    for relative in COMPOSITE_FILES:
        if not (repo_root / relative).is_file():
            raise ScaffoldError(
                f"{relative} is missing beside {COMPOSITE_ROOT}. The composite form is these files together "
                f"(ADR-226), and a host in some of them is one HostTableTests fails on.")

    return {
        COMPOSITE_PROJECT: update_project(repo_root, names, created),
        HOST_TABLE: update_host_table(repo_root, names),
        COMPOSITE_DEFAULTS: update_defaults(repo_root, names, port),
        COMPOSITE_DOCKERFILE: update_dockerfile(repo_root, names, port),
        COMPOSITE_COMPOSE: update_compose(repo_root, names, port, created[compose_unit(names)]),
    }
