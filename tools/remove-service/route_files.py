"""A removed service out of the gateway's route file, what those routes alone named, and every Compose unit's waits.

ADR-447. A cluster goes when it dials nothing but the service's hosts; its routes go with it, and then each permission
and limiter no route left names. ADR-104's list of what an operator may stop loses the service by its own name.
"""

from __future__ import annotations

import re
from pathlib import Path

from ci_files import indent
from scaffold import HOSTS, Names, ScaffoldError, read, restore

ROUTES = "src/Gateway/Gateway.Api/appsettings.json"
PROGRAM = "src/Gateway/Gateway.Api/Program.cs"
PERMISSIONS = "src/Gateway/Gateway.Api/GatewayPermissions.cs"
LIMITERS = "src/Gateway/Gateway.Api/GatewayRateLimiterPolicies.cs"
BUDGETS = "src/Gateway/Gateway.Api/GatewayRateLimitOptions.cs"
SWITCHES = "src/Gateway/Gateway.Api/SuspendedRoute.cs"
OWN_ROUTES = "deploy/helm/gateway/templates/own-routes.yaml"
COMPOSITE = "src/Composite/Platform.Composite/composite.json"
STRESS = ("deploy/compose/docker-compose.stress.yml", "deploy/compose/docker-compose.composite.stress.yml")
UNITS = "deploy/compose/services"
ROUTE_SUITE = "tests/Gateway.Api.Tests/RouteConfigurationTests.cs"
GRPC_SUITE = "tests/Gateway.Api.Tests/GrpcPathTests.cs"
BUDGET_SUITE = "tests/Gateway.Api.Tests/GatewayRateLimitOptionsTests.cs"

# A deployment's own routes name these two (ADR-280), so they stay with no shipped route left.
PLATFORM_LIMITERS = frozenset({"anonymous", "authenticated"})

ENTRY = re.compile(r'^ *"(?P<id>[^"]+)": \{$')
ADDRESS = re.compile(r'"Address": "https?://(?P<host>[^:/"]+)')
CONSTANT = re.compile(r'^    public const string (?P<name>\w+) = "(?P<value>[^"]+)";$')

SHIPPED = re.compile(r'^  "(?P<list>routes|clusters|suspendable|permissions|limiters)": \[(?P<ids>.*)\](?P<comma>,?)$')


def entries(lines: list[str], section: str) -> dict[str, tuple[int, int]]:
    """Each object of `Routes` or `Clusters`: its id, its first line and the one past its last."""
    opens = [i for i, line in enumerate(lines) if line == f'    "{section}": {{']
    if len(opens) != 1:
        raise ScaffoldError(f"{ROUTES}: {len(opens)} `{section}` objects at four spaces, where one is read")
    found: dict[str, tuple[int, int]] = {}
    at = opens[0] + 1
    while lines[at] not in ("    }", "    },"):
        if indent(lines[at]) == 6 and (entry := ENTRY.match(lines[at])) is not None:
            end = next(i for i in range(at, len(lines)) if lines[i] in ("      }", "      },"))
            found[entry["id"]] = (at, end + 1)
            at = end
        at += 1
    return found


def without_entry(lines: list[str], start: int, end: int) -> None:
    """The object and the comment that opens it; the last of its parent takes the comma of the one above it."""
    is_last = not lines[end - 1].endswith(",")
    while lines[start - 1].lstrip().startswith("//"):
        start -= 1
    del lines[start:end]
    if is_last:
        lines[start - 1] = lines[start - 1].removesuffix(",")


def values(lines: list[str], routes: dict[str, tuple[int, int]], key: str) -> dict[str, str]:
    """What each route names under the key, by the route's id."""
    pattern = re.compile(rf'^ *"{key}": "(?P<value>[^"]+)",?$')
    return {
        name: match["value"]
        for name, (start, end) in routes.items()
        for line in lines[start:end] if (match := pattern.match(line)) is not None
    }


def without_member(lines: list[str], first: int, last: int) -> None:
    """A C# member or statement, its comment and the blank line that set it apart."""
    while lines[first - 1].lstrip().startswith("//"):
        first -= 1
    del lines[first:last + 1]
    if not lines[first - 1] and (not lines[first] or lines[first].strip() == "}"):
        del lines[first - 1]


def without_constants(lines: list[str], dropped: set[str]) -> list[str]:
    """Each constant whose value nothing names any longer; the constants' names."""
    names: list[str] = []
    for at in reversed([i for i, line in enumerate(lines) if CONSTANT.match(line)]):
        found = CONSTANT.match(lines[at])
        if found["value"] in dropped:
            names.append(found["name"])
            without_member(lines, at, at)
    return names


def without_limiter(lines: list[str], limiter: str) -> None:
    """The policy's registration in Program.cs, from its `options.AddPolicy(` to the line that closes it."""
    at = next((i for i, line in enumerate(lines) if line.strip() == f"{Path(LIMITERS).stem}.{limiter},"), None)
    if at is None or lines[at - 1].strip() != "options.AddPolicy(":
        raise ScaffoldError(f"{PROGRAM}: no `options.AddPolicy(` that opens on {limiter}")
    without_member(lines, at - 1, next(i for i in range(at, len(lines)) if lines[i].endswith("}));")))


def without_budget(lines: list[str], limiter: str) -> None:
    """The limiter's budget and the validator's refusal of a bad one, which is an `if` and the line below it."""
    budget = re.compile(rf"\b{limiter}(?:Permit|Queue)Limit\b")
    for at in reversed([i for i, line in enumerate(lines) if budget.search(line)]):
        if lines[at].startswith("    public int "):
            without_member(lines, at, at)
        elif lines[at].lstrip().startswith("if ("):
            without_member(lines, at, at + 1)


def without_waits(lines: list[str], services: set[str]) -> list[str]:
    """The unit less each `depends_on` entry for a service that is gone, a comment with no entry left under it, and a
    `depends_on` left with none."""
    wait = re.compile(r"^      (?P<name>[\w-]+): \{ condition: \w+ \}$")
    left: list[str] = []
    is_cut = False
    for line in [*lines, ""]:
        if (found := wait.match(line)) is not None and found["name"] in services:
            is_cut = True
            continue
        if is_cut and found is None:
            while left[-1].startswith("      #"):
                left.pop()
        is_cut = False
        left.append(line)
    left.pop()
    return [
        line for i, line in enumerate(left)
        if line != "    depends_on:" or i + 1 < len(left) and indent(left[i + 1]) > 4
    ]


def without_routes(repo_root: Path, names: Names, unit: str, updated: dict[str, str]) -> dict[str, str]:
    """The edits, over those already made, for a tree that has a gateway; `unit` is the service's own Compose file."""
    edits: dict[str, str] = {}

    def edit(relative: str, change) -> None:
        if not (repo_root / relative).is_file():
            return
        text, newline = read(repo_root, relative)
        if (made := edits.get(relative, updated.get(relative))) is not None:
            text = made.replace("\r\n", "\n")
        lines = text.split("\n")
        lines = change(lines) or lines
        if (edited := "\n".join(lines)) != text:
            edits[relative] = restore(edited, newline)

    if (repo_root / unit).is_file():
        gone = set(re.findall(r"^  ([\w-]+):$", read(repo_root, unit)[0], re.MULTILINE))
        for path in sorted((repo_root / UNITS).glob("*.yml")):
            if (relative := f"{UNITS}/{path.name}") != unit:
                edit(relative, lambda lines: without_waits(lines, gone))

    if not (repo_root / ROUTES).is_file():
        return edits
    lines = read(repo_root, ROUTES)[0].split("\n")
    routes, clusters = entries(lines, "Routes"), entries(lines, "Clusters")
    hosts = {f"{names.lower}-{host.lower()}" for host in HOSTS}
    dialled = {name: set(ADDRESS.findall("\n".join(lines[start:end]))) for name, (start, end) in clusters.items()}
    lost = {name for name, addresses in dialled.items() if addresses and addresses <= hosts}
    served = values(lines, routes, "ClusterId")
    cut = {name for name in routes if served.get(name) in lost}

    def only_cut_ones_name(key: str) -> set[str]:
        named = values(lines, routes, key)
        return {named[name] for name in cut & named.keys()} - {named[name] for name in named.keys() - cut}

    permissions = only_cut_ones_name("AuthorizationPolicy")
    limiters = only_cut_ones_name("RateLimiterPolicy") - PLATFORM_LIMITERS

    def without_entries(text: list[str]) -> None:
        spans = [clusters[name] for name in lost] + [routes[name] for name in cut]
        for start, end in sorted(spans, reverse=True):
            without_entry(text, start, end)

    def without_composite_clusters(text: list[str]) -> None:
        for name in lost:
            opens = f'          "{name}": {{ "Destinations":'
            for at in [i for i, line in enumerate(text) if line.startswith(opens)]:
                without_entry(text, at, at + 1)

    def without_lines(pattern: str):
        return lambda text: [line for line in text if not re.search(pattern, line)]

    edit(ROUTES, without_entries)
    edit(COMPOSITE, without_composite_clusters)
    # ADR-104's list holds services with no route too, so the service's own name decides, routed or not.
    listed = re.compile(rf'"{names.lower}", |, "{names.lower}"|"{names.lower}" ')
    edit(SWITCHES, lambda text: [listed.sub("", line) if "new HashSet<string>(" in line else line for line in text])
    edit(GRPC_SUITE, without_lines(rf'^ +"/{names.lower}\.'))

    shipped = {
        "routes": cut,
        "clusters": lost,
        "suspendable": {names.lower},
        "permissions": permissions,
        "limiters": limiters,
    }

    def without_shipped(text: list[str]) -> list[str]:
        """The gateway chart's own list of what the image holds, which its smoke run compares with the image's."""
        for at, line in enumerate(text):
            if (found := SHIPPED.match(line)) is not None:
                kept = [one for one in re.findall('"([^"]+)"', found["ids"]) if one not in shipped[found["list"]]]
                text[at] = f'  "{found["list"]}": [{", ".join(f'"{one}"' for one in kept)}]{found["comma"]}'
        return text

    edit(OWN_ROUTES, without_shipped)
    if not lost:
        return edits

    def without_groups(text: list[str]) -> list[str]:
        """The clusters' own groups, and the public routes, which the suite lists by hand."""
        group = re.compile(rf'^            \["(?:{"|".join(sorted(lost))})"\] =\s*\[[^\]]*\],?\n', re.MULTILINE)
        kept = group.sub("", "\n".join(text)).split("\n")
        return without_lines(rf'^ +"(?:{"|".join(sorted(cut))}) [A-Z,]* [\w-]+",?$')(kept) if cut else kept

    edit(ROUTE_SUITE, without_groups)

    constants: list[str] = []
    edit(PERMISSIONS, lambda text: constants.extend(without_constants(text, permissions)))
    if constants:
        edit(PROGRAM, without_lines(rf"^ +\.AddPolicy\({Path(PERMISSIONS).stem}\.(?:{'|'.join(constants)}),"))

    registered: list[str] = []
    edit(LIMITERS, lambda text: registered.extend(without_constants(text, limiters)))
    if not registered:
        return edits
    one_of = "|".join(registered)
    budget = without_lines(rf"(?:\b|__)(?:{one_of})(?:Permit|Queue)Limit\b")

    def without_registrations(text: list[str]) -> None:
        for limiter in registered:
            without_limiter(text, limiter)

    def without_budgets(text: list[str]) -> None:
        for limiter in registered:
            without_budget(text, limiter)

    edit(PROGRAM, without_registrations)
    edit(
        LIMITERS,
        lambda text: [
            re.sub(rf", (?:{one_of})\b", "", line) if " All = [" in line else line for line in text
        ])
    edit(BUDGETS, without_budgets)
    for relative in (*STRESS, BUDGET_SUITE):
        edit(relative, budget)
    return edits
