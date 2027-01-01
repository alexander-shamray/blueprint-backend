#!/usr/bin/env python3
"""Gate for the broker's per-service permissions (ADR-036): each service may use what its own code needs and write
nothing of another's, both read from the code. The broker refuses a grant too narrow while the service stays healthy.

    py -3.14 deploy/compose/rabbitmq/check_permissions.py"""

from __future__ import annotations

import functools
import json
import re
import sys
from collections.abc import Sequence
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "workflow_paths"))
import workflow_paths  # noqa: E402  (ADR-132 holds the workflow-filter checks there)

ROOT = Path(__file__).resolve().parents[3]
HERE = ROOT / "deploy" / "compose" / "rabbitmq"
DEFINITIONS = HERE / "definitions.json"
WORKFLOW_PATH = ".github/workflows/broker-permissions.yml"
WORKFLOW = ROOT / WORKFLOW_PATH

SERVICES = ROOT / "src" / "Services"
# The hosts' tree (§4.1). A host has no Infrastructure project (§4.1), so a
# consuming host keeps its Messaging directory at its own project's root.
HOSTS = ROOT / "src" / "BFF"
CONTRACTS = ROOT / "src" / "BuildingBlocks" / "Common.Contracts"
DOCKERFILE = HERE / "Dockerfile"
TESTS = ROOT / "tests"

# Found by what a file constructs, not by where it sits or what it is called.
# A name in a constant covers the files it names and no others, and a gate
# that stops covering the newest surface without a word is the failure
# CLAUDE.md calls this repository's most-repeated. A fixture under any name,
# anywhere under tests/, starts a broker by constructing one.
BROKER_CONTAINER = re.compile(r"\bnew\s+RabbitMqBuilder\s*\(")

# EVERY PATH OUTSIDE deploy/compose/rabbitmq THAT THIS SCRIPT READS, declared
# once, on deploy/helm/smoke.sh's terms and check.py's. The workflow's filters
# must cover each, or a change to one is a green pull request that skips the
# gate watching it — and docs/lessons.md records that a fourth copy of this pattern
# arrives owing a test whose subject is the READS rather than the workflow,
# because a list can only be compared for entries it already contains. That is
# check 7 here.
SOURCE_INPUTS = [
    "src/Services",
    "src/BFF",
    "src/BuildingBlocks/Common.Contracts",
    "tests",
    workflow_paths.HOME,
]

# A service's broker account is its name plus this suffix, and the contract
# namespace it OWNS follows from the same name: `catalog-svc` owns
# `Common.Contracts.Catalog.V1:`. Derived rather than listed, since a list
# would miss a service the scaffold adds. The floors in main() assert the
# derivation resolves, so a misnamed account fails instead of matching nothing.
USER_SUFFIX = "-svc"

# MassTransit's own exchanges, which every service declares and writes. Fault
# reporting is the error path §13.6 pages on, so a service that cannot publish
# a fault fails INTO the silence that alert exists to break.
#
# Found by running an exploit probe rather than by reading: normal operation
# never faults, so `MassTransit:ReceiveFault` did not appear in a topology
# capture taken from a healthy stack. **A runtime capture shows what RAN, not
# what CAN run** — the same reason `payments-commands` is derived from
# `Endpoints.cs` below and not from a broker, having never been reached by a
# saga with no Inventory service to answer it.
FRAMEWORK_PREFIX = "MassTransit:"

# RabbitMqMessageNameFormatter's names for the fault hierarchy: `ReceiveFault`
# and `Fault<T>` both extend the root `Fault`, and a generic's argument sits
# between `--` separators with its own namespace.
FAULT_ROOT = f"{FRAMEWORK_PREFIX}Fault"


def fault_of(prefix: str, name: str = "Anything") -> str:
    """The fault exchange for one message type, `MassTransit:Fault--<ns>:<type>--`."""
    return f"{FAULT_ROOT}--{prefix}{name}--"


def fault_probes(prefix: str, names: dict[str, set[str]]) -> list[str]:
    """The fault exchanges a read on one namespace's faults is tested against, as `probes` tests a write."""
    return [fault_of(prefix), *(fault_of(prefix, name) for name in sorted(names.get(prefix, ())))]


# The polymorphic publish exchange. MassTransit binds each concrete contract
# exchange to one exchange per interface the message implements, and the
# sender declares that binding: `exchange.bind` takes write on the
# destination, which is this exchange, and read on the source, which is the
# concrete contract. So a publisher declares and writes it and a consumer
# needs no read here — a grant that enumerates contract prefixes rather than
# naming `Common\.Contracts` whole is not thereby too narrow, because the
# read a consumer does need is on its peer's concrete contract exchange.
INTERFACE_EXCHANGE = "Common.Contracts:IIntegrationEvent"

# The exchanges every vhost carries, none of which MassTransit uses. A write on amq.default reaches any queue by name,
# however else the account is bounded; a read on amq.rabbitmq.trace receives every message published in the vhost once
# tracing is on; the rest reach only queues bound to them, and binding a peer's queue is refused below.
BUILT_IN_EXCHANGES = [
    "amq.default",
    "amq.direct",
    "amq.fanout",
    "amq.headers",
    "amq.match",
    "amq.rabbitmq.trace",
    "amq.topic"]

# The one account here that is not a service's, and the one tag any account may
# hold: ADR-072 decides both, main holds the tag and check_operator the grant.
OPERATOR = "dead-letter-operator"
OPERATOR_TAGS = ["management"]

# A service outside the platform has no source here to derive a grant from, so its grant says what it does, and what
# that takes is stated: an event consumed, a context of its own published, an erasure request answered (ADR-278), an
# order amended and packed (ADR-338), another outside service's event consumed (ADR-376).
OUTSIDE_EXAMPLE = HERE / "outside-service.json"
RESPONDER_EXAMPLE = HERE / "outside-responder.json"
OUTSIDE_ACCOUNT = re.compile(rf"[a-z][a-z0-9-]*{USER_SUFFIX}")
# What a grant that hears another outside service is spelled with: no probe knows that service's other events.
NAMES_ALONE = re.compile(r"(?:[\w:^$|()-]|\\\.)*")
# One token of such a spelling, a name's run of characters being one (ADR-378).
SPELLED = re.compile(r"\\\.|[\w:-]+|[$^|()]")
COMPLETIONS = "privacy-completions"
PICKING_EXAMPLE = HERE / "outside-picking.json"
# The one other queue an outside account may write, since it takes a picking service's commands alone (ADR-338).
PICKING = "ordering-picking-commands"
PRIVACY_CONTRACTS = "Common.Contracts.Privacy.V1:"
# The request about a customer and the one about a worker (ADR-276), and the close both end in.
ERASURE_REQUESTS = ("PersonalDataDeleteRequested", "WorkerPersonalDataDeleteRequested")
ERASURE_CLOSE = "PersonalDataDeleteClosed"
VERBS = ("configure", "write", "read")

# The keys this gate judges, and the ones that only describe the export. The
# broker imports every other key at boot, so each must stay empty or be judged.
JUDGED = {"users", "vhosts", "permissions"}
METADATA = {"rabbit_version", "rabbitmq_version", "product_name", "product_version"}
VHOST = "/"

NAMESPACE = re.compile(r"^namespace\s+([A-Za-z0-9_.]+);", re.M)
TYPE_DECLARATION = re.compile(
    r"^\s*(?:\[(?:[^\[\]\n]|\[[^\[\]\n]*\])*\]\s*)*"
    r"(?:(?:public|internal|private|protected|sealed|static|partial|abstract|readonly|file|new|unsafe|ref)\s+)*"
    r"(?:record\s+(?:struct|class)|record|class|interface|struct|enum)\s+([A-Za-z_]\w*)",
    re.M)

failures: list[str] = []


def fail(message: str) -> None:
    failures.append(message)


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def matches(pattern: str, resource: str) -> bool:
    """RabbitMQ applies a permission as an unanchored Erlang regex."""
    # An empty pattern is RabbitMQ's spelling of no permission, not a regex matching everything.
    return pattern != "" and re.search(pattern, resource) is not None


def owned_contracts(user: str, prefixes: set[str]) -> set[str]:
    """`catalog-svc` -> `Common.Contracts.Catalog.V1:`, declared or not, and each later version that is (ADR-282)."""
    context = f"Common.Contracts.{user[: -len(USER_SUFFIX)].capitalize()}.V"
    return {f"{context}1:"} | {p for p in prefixes if re.fullmatch(rf"{re.escape(context)}\d+:", p)}


def derived_names(queue: str) -> set[str]:
    """The resources MassTransit derives from a receive endpoint's name.

    The endpoint is a queue and a fanout exchange sharing the name; the delayed
    scheduler adds `<queue>_delay` (ADR-021 — measured, and named after the
    ENDPOINT rather than after the message, which is what makes a per-service
    prefix sufficient); and a faulted or unroutable message goes to
    `<queue>_error` and `<queue>_skipped`, which §13.6 alerts on.
    """
    return {queue, f"{queue}_delay", f"{queue}_error", f"{queue}_skipped"}


def messaging_dirs() -> dict[str, Path]:
    """Every service's and host's Messaging directory, keyed by its tree's name, so the BFF's is bff-svc.

    Globbed, so a service §4.5's scaffold renders is read the day it lands. A
    second directory on one key is refused, or it would replace the first unchecked.
    """
    found: dict[str, Path] = {}
    paths = [*sorted(SERVICES.glob("*/*.Infrastructure/Messaging")), *sorted(HOSTS.glob("*/Messaging"))]
    for path in paths:
        if not path.is_dir():
            continue
        key = path.parents[1].name
        if key in found:
            fail(f"{key}: two Messaging directories key to one account, "
                 f"{found[key].relative_to(found[key].parents[2]).as_posix()} and "
                 f"{path.relative_to(path.parents[2]).as_posix()} — key a host by its project")
            continue
        found[key] = path
    return found


def has_service(directories: dict[str, Path]) -> bool:
    """Whether a service's tree is among them. The empty platform has the BFF's alone, whose bus may hear nothing and
    send nothing (ADR-457), so the floors on what was read ask only where a service is."""
    return any(path.is_relative_to(SERVICES) for path in directories.values())


def has_contracts() -> bool:
    """Whether a context has a version's directory. The empty platform has none (ADR-459), so the floors on the
    namespaces and the events read ask only where one is."""
    return any(CONTRACTS.glob("*/V*/*.cs"))


def addressed(directory: Path, scheme: str) -> set[str]:
    """Every endpoint a service addresses as `scheme:NAME`, the name a literal or one interpolated constant.

    A constant is read from the same Messaging tree, and one it does not declare is refused: an address
    nobody reads is a sender no check counts.
    """
    code = "\n".join(read(path) for path in sorted(directory.rglob("*.cs")))
    found = set(re.findall(rf'new\("{scheme}:([A-Za-z0-9._-]+)"\)', code))
    for constant in set(re.findall(rf'new\(\$"{scheme}:\{{(?:\w+\.)*(\w+)\}}"\)', code)):
        values = set(re.findall(rf'\b{constant} = "([A-Za-z0-9._-]+)"', code))
        if not values:
            fail(f"{directory.parent.name}: an address interpolates `{constant}`, and its Messaging code "
                 f"declares no such constant, so nothing here can tell which `{scheme}:` endpoint it sends to")
        found |= values
    return found


def sends_and_consumes(directory: Path) -> tuple[set[str], set[str]]:
    """What a service SENDS to, and what it RUNS, from its own source.

    `queue:NAME` addresses are peer command endpoints the service drives;
    `…Queue = "NAME"` constants are the receive endpoints it hosts. Both are
    read as text, because this gate runs before anything is restored.
    """
    consumes: set[str] = set()
    for path in sorted(directory.rglob("*.cs")):
        consumes |= set(re.findall(r'Queue = "([A-Za-z0-9._-]+)"', read(path)))
    return addressed(directory, "queue"), consumes


def exchange_sends(directory: Path) -> set[str]:
    """The peer endpoints a service sends to as `exchange:NAME`, which declares the exchange and binds nothing.

    The endpoint's own receive side declares the queue and its binding, so the sender is owed configure and
    write on the name and never read: the queue shares it, and read on it is a consume of the owner's work.
    """
    return addressed(directory, "exchange")


def private_namespaces(directory: Path) -> set[str]:
    """The exchange prefixes of a service's own messages: every namespace its Messaging tree declares.

    §9.6's timeouts live there rather than in `Common.Contracts`, and no peer may publish
    them, or it could forge a saga timeout. Read from the source, so a renamed one moves with it.
    """
    return {f"{namespace}:" for path in sorted(directory.rglob("*.cs")) for namespace in NAMESPACE.findall(read(path))}


def type_arguments(code: str) -> set[str]:
    """Every type named in a `<...>` list, innermost first so a nested list leaves its neighbours whole.

    Less its qualifier, so `V2.OrderPlaced` is the `OrderPlaced` the context it aliases declares.
    """
    found: set[str] = set()
    innermost = re.compile(r"<([^<>(){};=]*)>")
    while listed := innermost.findall(code):
        found |= {part.strip().rpartition(".")[2] for group in listed for part in group.split(",")
                  if re.fullmatch(r"\s*[A-Za-z_][\w.]*\s*", part)}
        code = innermost.sub("", code)
    return found


def referenced_contexts(directory: Path, names: dict[str, set[str]]) -> set[str]:
    """Every `Common.Contracts.<Context>.V<n>:` prefix a service's Messaging code names, or consumes a type of.

    A type argument one context alone declares counts, as in `IntegrationEventConsumer<T>` or
    `Event<T>`, so a namespace a global using imports is not missed and a property of that name is.
    """
    owners = contract_owners(names)
    found: set[str] = set()
    for path in sorted(directory.rglob("*.cs")):
        code = code_only(read(path), keep_strings=False)
        found |= {f"{match}:" for match in re.findall(r"\bCommon\.Contracts\.[A-Za-z0-9_]+\.V\d+\b", code)}
        for identifier in type_arguments(code):
            if len(owners.get(identifier, ())) == 1:
                found |= owners[identifier]
    return found


def contract_owners(names: dict[str, set[str]]) -> dict[str, set[str]]:
    """Each type name `Common.Contracts` declares, and the context prefixes declaring it."""
    owners: dict[str, set[str]] = {}
    for prefix, declared in names.items():
        if prefix.startswith("Common.Contracts."):
            for type_name in declared:
                owners.setdefault(type_name, set()).add(prefix)
    return owners


def consumed_types(directory: Path, names: dict[str, set[str]], referenced: set[str]) -> set[tuple[str, str]]:
    """Each `(prefix, type)` of `Common.Contracts` a service's Messaging code takes as a type argument.

    A consumer's fault is published for the type it consumed, so these are the fault exchanges its read is owed.
    A name two contexts declare counts in each the service references, so an ambiguity widens the grant owed.
    """
    owners = contract_owners(names)
    found: set[tuple[str, str]] = set()
    for path in sorted(directory.rglob("*.cs")):
        for identifier in type_arguments(code_only(read(path), keep_strings=False)):
            held = owners.get(identifier, set())
            found |= {(prefix, identifier) for prefix in (held if len(held) == 1 else held & referenced)}
    return found


def declared_names(paths) -> dict[str, set[str]]:
    """Every type each file declares, keyed by its namespace's exchange prefix.

    MassTransit names a message's exchange `<namespace>:<type>`, so these are
    the real names a foreign write is probed with, beside one invented name.
    """
    names: dict[str, set[str]] = {}
    for path in paths:
        text = read(path)
        for namespace in NAMESPACE.findall(text):
            names.setdefault(f"{namespace}:", set()).update(type_names(text))
    return names


def type_names(text: str) -> set[str]:
    """Each declared type by its exchange name: RabbitMqMessageNameFormatter joins a nested one `Outer-Inner`."""
    code = code_only(text, keep_strings=False)
    found: set[str] = set()
    enclosing: list[tuple[str, int]] = []
    depth = 0
    pending = None
    for match in re.finditer(rf"{TYPE_DECLARATION.pattern}|[{{}};]", code, re.M):
        token = match.group(0)
        if token not in ("{", "}", ";"):
            declared = TYPE_DECLARATION.match(token).group(1)
            pending = "-".join([*(name for name, _ in enclosing[-1:]), declared])
            found.add(pending)
        elif token == "{":
            depth += 1
            if pending:
                enclosing.append((pending, depth))
                pending = None
        elif token == "}":
            if enclosing and enclosing[-1][1] == depth:
                enclosing.pop()
            depth -= 1
        else:
            pending = None
    return found


def probes(prefix: str, names: dict[str, set[str]]) -> list[str]:
    """The resources a write on one namespace is tested against."""
    return [f"{prefix}Anything", *(f"{prefix}{name}" for name in sorted(names.get(prefix, ())))]


def first_covered(pattern: str, resources) -> str | None:
    return next((resource for resource in resources if matches(pattern, resource)), None)


def publishes(service: str) -> bool:
    """Whether a service can publish at all: §4.1 gives it a Domain project.

    One with none raises no event for §9.3's mapper to translate (§3.2), so its
    account is owed no write on any `Common.Contracts` exchange.
    """
    return any((SERVICES / service).glob(f"{service}.Domain/*.csproj"))


def integration_events() -> set[str]:
    """The exchange of every event the platform publishes, which is what a service outside it may bind to.

    A command reaches its queue by name and never through its type's exchange, so no binding names one.
    """
    declared = re.compile(rf"\brecord\s+([A-Za-z_]\w*)\s*:\s*{INTERFACE_EXCHANGE.split(':')[1]}\b")
    found = set()
    for path in CONTRACTS.rglob("*.cs"):
        text = code_only(read(path), keep_strings=False)
        for namespace in NAMESPACE.findall(text):
            found |= {f"{namespace}:{event}" for event in declared.findall(text)}
    return found


def contract_prefixes() -> set[str]:
    """Every `Common.Contracts.<Context>.V<n>:` exchange prefix, from namespaces."""
    prefixes = set()
    for path in CONTRACTS.rglob("*.cs"):
        for namespace in NAMESPACE.findall(read(path)):
            if namespace.count(".") >= 2:
                prefixes.add(f"{namespace}:")
    return prefixes


def check_definitions_shape(definitions: dict, label: str = "definitions.json") -> None:
    """The file holds nothing the broker imports and this gate does not judge.

    RabbitMQ keeps one grant per user and vhost, and the checks below key a
    grant by its user, so a second vhost or a second entry would be unread.
    """
    for key, value in sorted(definitions.items()):
        if key not in JUDGED | METADATA and value:
            fail(f"{label}: `{key}` is not empty, and this gate judges nothing in it. "
                 f"A binding, policy or shovel imported at boot can route one service's "
                 f"writes into a peer's queue with every permission below unchanged")
    vhosts = [vhost.get("name") for vhost in definitions.get("vhosts") or []]
    if vhosts != [VHOST]:
        fail(f"{label}: vhosts are {vhosts}, not exactly `{VHOST}`. The Dockerfile "
             f"keeps one vhost deliberately, and a grant on another is one this gate keys wrongly")
    seen: set[str] = set()
    for entry in definitions.get("permissions") or []:
        if entry.get("vhost") != VHOST:
            fail(f"{entry.get('user')}: holds a grant on vhost `{entry.get('vhost')}`, not `{VHOST}`")
        if entry.get("user") in seen:
            fail(f"{entry.get('user')}: holds two permission entries, and only one is judged")
        seen.add(entry.get("user"))
    named: set[str] = set()
    for user in definitions.get("users") or []:
        if user.get("name") in named:
            fail(f"{user.get('name')}: is declared twice, and only one declaration's tags are judged")
        named.add(user.get("name"))


def main(given: Sequence[Path] = ()) -> int:
    """The gate, and the definitions files named on its command line, each for services outside it (ADR-278)."""
    for path in (DEFINITIONS, WORKFLOW, SERVICES, HOSTS, CONTRACTS, DOCKERFILE, TESTS):
        if not path.exists():
            fail(f"missing: {path.relative_to(ROOT).as_posix()}")
    if failures:
        return report()

    definitions = json.loads(read(DEFINITIONS))
    check_definitions_shape(definitions)
    if failures:
        return report()
    permissions = {entry["user"]: entry for entry in definitions["permissions"]}
    users = {user["name"] for user in definitions["users"]}
    tags = {user["name"]: user.get("tags") or [] for user in definitions["users"]}

    directories = messaging_dirs()
    prefixes = contract_prefixes()
    code = {name: sends_and_consumes(path) for name, path in directories.items()}
    exchanges = {name: exchange_sends(path) for name, path in directories.items()}
    private = {name: private_namespaces(path) for name, path in directories.items()}
    names = declared_names([
        *CONTRACTS.rglob("*.cs"),
        *(path for directory in directories.values() for path in directory.rglob("*.cs"))])
    referenced = {name: referenced_contexts(path, names) & prefixes for name, path in directories.items()}
    types = {name: consumed_types(path, names, referenced[name]) for name, path in directories.items()}

    # THE GATE'S OWN SUBJECT, before anything relies on it. A scan that found
    # nothing would agree with any permission set at all, which is this
    # repository's most-repeated failure pointed at its newest surface.
    if not directories:
        fail("src/Services: found no */*.Infrastructure/Messaging directory — the glob")
    if not prefixes and has_contracts():
        fail("Common.Contracts: found no versioned namespaces — the pattern")
    if not users:
        fail("definitions.json declares no users")
    services_read = has_service(directories)
    # Either scheme, since one pattern reads both and the saga, which alone sends by `queue:`, may be gone (ADR-447).
    if services_read and not any(sends for sends, _ in code.values()) and not any(exchanges.values()):
        fail("no service declares a `queue:` or `exchange:` address — the pattern, not the source")
    if services_read and not any(consumes for _, consumes in code.values()):
        fail("no service declares a receive endpoint — the pattern, not the source")
    if not any(private.values()):
        fail("no service's Messaging namespace could be read — the pattern, not the "
             "source. Every private-vocabulary check below would pass vacuously")
    if services_read and not any(referenced.values()):
        fail("no service's Messaging code names a Common.Contracts context — the pattern, not the "
             "source. Every configure and read bound below would refuse the contexts consumed")
    for prefix in sorted(prefixes | set().union(*private.values())):
        if not names.get(prefix):
            fail(f"`{prefix}` declares no type the pattern can read — the pattern, not the "
                 f"source. A write naming one of its messages would be probed with none")
    if failures:
        return report()

    services = sorted(user for user in users if user.endswith(USER_SUFFIX))
    if not services:
        fail(f"definitions.json declares no `*{USER_SUFFIX}` accounts — the naming "
             f"convention this gate derives ownership from, not the file")
    for user in services:
        if user not in permissions:
            fail(f"definitions.json declares user {user} with no permissions")
    for user in permissions:
        if user not in users:
            fail(f"definitions.json grants permissions to {user}, which is not a user")
    if failures:
        return report()

    # `guest` is not a user here. RabbitMQ seeds it only when it boots with an
    # empty database and skips that when definitions are imported, so its
    # absence from this file is what removes it — an entry would put back the
    # single shared principal #44 is about.
    if "guest" in users:
        fail("definitions.json declares `guest`. That account is what #44 is about — "
             "one principal, tagged administrator, reachable from any container")
    for user, held in sorted(tags.items()):
        if held and not (user == OPERATOR and held == OPERATOR_TAGS):
            fail(f"{user}: carries tags {held}. A service account needs none, and "
                 f"`administrator` is what made `guest` worth stealing")

    for user in sorted(users - set(services) - {OPERATOR, "guest"}):
        fail(f"{user}: is neither a `*{USER_SUFFIX}` service account nor {OPERATOR}, "
             f"so nothing here derives what it may touch")

    # Every service with a broker account has source, and every service with
    # source has a broker account. Both directions, because a service the
    # scaffold rendered and nobody granted cannot connect at all, and an
    # account for a service that no longer exists is a live credential nothing
    # uses.
    named = {name.lower() for name in directories}
    for user in services:
        if user[: -len(USER_SUFFIX)] not in named:
            fail(f"{user}: has broker permissions and no messaging source under "
                 f"src/Services or src/BFF. Delete the account or restore the source")
    for name in sorted(directories):
        if f"{name.lower()}{USER_SUFFIX}" not in users:
            fail(f"{name}: has messaging source and no broker account in "
                 f"definitions.json, so it cannot authenticate at all (#44)")
    if failures:
        return report()

    # A `queue:` send binds the queue, which takes read on the same-name exchange, and that read consumes the
    # queue too, so a peer's queue sent to that way has no other sender: one swallowing its own is ADR-036's
    # residual. The service that runs the queue reads it anyway, so its own `queue:` send takes nothing more.
    senders: dict[str, list[str]] = {}
    binders: dict[str, list[str]] = {}
    for key in sorted(code):
        account = f"{key.lower()}{USER_SUFFIX}"
        for queue in code[key][0] | exchanges[key]:
            senders.setdefault(queue, []).append(account)
        for queue in code[key][0] - code[key][1]:
            binders.setdefault(queue, []).append(account)
    for queue, bound in sorted(binders.items()):
        if len(senders[queue]) > 1:
            fail(f"`{queue}`: {len(senders[queue])} services send to it ({', '.join(senders[queue])}), and "
                 f"{', '.join(bound)} by `queue:{queue}`, which binds it, so the read that bind takes consumes "
                 f"what the others send. Send to `exchange:{queue}` instead")

    for user in services:
        entry = permissions[user]
        name = user[: -len(USER_SUFFIX)]
        sends, consumes = code[next(k for k in directories if k.lower() == name)]

        # 1. It may drive every queue its own code addresses. `write` is the
        #    publish; `read` is needed too, because MassTransit declares and
        #    BINDS the destination and `queue.bind` takes read on the exchange
        #    — measured, as a refusal on `inventory-commands` with write
        #    already granted.
        for queue in sorted(sends):
            for verb in ("configure", "write", "read"):
                if not matches(entry[verb], queue):
                    fail(f"{user}: {verb} does not cover `{queue}`, which its own "
                         f"Endpoints addresses. The send is refused and MassTransit "
                         f"retries the topology for ever, service healthy and silent")

        # 1b. An `exchange:` send declares and writes the exchange and binds nothing. Read there is
        #     owed nothing, and it consumes the queue of the same name, which is the endpoint's own.
        service = next(k for k in directories if k.lower() == name)
        for endpoint in sorted(exchanges[service]):
            for verb in ("configure", "write"):
                if not matches(entry[verb], endpoint):
                    fail(f"{user}: {verb} does not cover `{endpoint}`, the exchange its own Endpoints "
                         f"addresses. The send is refused and the message goes nowhere")
            if not endpoint.startswith(f"{name}-") and matches(entry["read"], endpoint):
                fail(f"{user}: read COVERS `{endpoint}`, which it sends to by exchange and so never binds. "
                     f"The queue shares the name, and read consumes the messages its peers send there")

        # 2. It may run every receive endpoint it declares, and the three names
        #    MassTransit derives from each.
        for queue in sorted(consumes):
            for derived in sorted(derived_names(queue)):
                for verb in ("configure", "write", "read"):
                    if not matches(entry[verb], derived):
                        fail(f"{user}: {verb} does not cover `{derived}`, derived from "
                             f"its receive endpoint `{queue}`")

        # 3. It declares and writes the framework's fault exchanges and, if it
        #    publishes, the polymorphic interface exchange.
        owed = (f"{FRAMEWORK_PREFIX}ReceiveFault", *((INTERFACE_EXCHANGE,) if publishes(service) else ()))
        for resource in owed:
            for verb in ("configure", "write"):
                if not matches(entry[verb], resource):
                    fail(f"{user}: {verb} does not cover `{resource}`")

        # 3b. A service that publishes nothing writes no contract exchange at
        #     all, the interface one and its own context's included (ADR-036).
        if not publishes(service):
            covered = (
                first_covered(entry["write"], [INTERFACE_EXCHANGE]),
                *(first_covered(entry["write"], probes(owned, names))
                  for owned in sorted(owned_contracts(user, prefixes))))
            for resource in filter(None, covered):
                fail(f"{user}: write COVERS `{resource}`, and the service has no Domain "
                     f"project to publish from (§4.1, §3.2)")
            if matches(entry["configure"], INTERFACE_EXCHANGE):
                fail(f"{user}: configure COVERS `{INTERFACE_EXCHANGE}`, which only a publisher "
                     f"declares, and the service has no Domain project to publish from (§4.1)")

        # 3c. Nobody reads the interface exchange: it is only ever a binding's
        #     destination, and a queue bound to it receives every context's events.
        if matches(entry["read"], INTERFACE_EXCHANGE):
            fail(f"{user}: read COVERS `{INTERFACE_EXCHANGE}`. A queue of its own bound there "
                 f"receives every integration event of every context")

        # 3d. A fault's publish binds `ReceiveFault` and each `Fault--<type>--` to the root `Fault` interface,
        #     so read is owed on those sources and never on the root: per contract type consumed, and on the
        #     service's own Messaging namespaces whole, which no peer consumes (ADR-192).
        sources = [
            f"{FRAMEWORK_PREFIX}ReceiveFault",
            *(fault_of(prefix, name) for prefix, name in sorted(types[service])),
            *(fault_of(prefix) for prefix in sorted(private[service]))]
        for resource in sources:
            if not matches(entry["read"], resource):
                fail(f"{user}: read does not cover `{resource}`, the source of the binding a "
                     f"fault's publish declares, so the fault is refused (§13.6)")
        if matches(entry["read"], FAULT_ROOT):
            fail(f"{user}: read COVERS `{FAULT_ROOT}`, which no fault's publish binds from. A "
                 f"queue of its own bound there receives every service's faults")
        if matches(entry["read"], f"{FRAMEWORK_PREFIX}Anything"):
            fail(f"{user}: read COVERS `{FRAMEWORK_PREFIX}Anything`, beyond the fault exchanges "
                 f"a fault's publish binds from")
        # A fault carries the message that faulted, so read on the fault exchange of a type it does not consume
        # receives a peer consumer's messages whole, in a namespace both consume as well: check 5, one exchange over.
        root = f"{INTERFACE_EXCHANGE.split(':')[0]}:"
        for prefix in sorted((prefixes | {root} | set().union(*private.values())) - private[service]):
            resource = first_covered(
                entry["read"],
                [probe for probe in fault_probes(prefix, names)
                 if probe not in sources])
            if resource:
                fail(f"{user}: read COVERS `{resource}`, a fault exchange in `{prefix}` of a type it does not "
                     f"consume. A queue of its own bound there receives each faulted message whole")
        if matches(entry["read"], fault_of("Elsewhere:")):
            fail(f"{user}: read COVERS `{fault_of('Elsewhere:')}`, a fault exchange in no namespace "
                 f"it consumes")

        # 4. It may publish its OWN context's contracts — WHERE IT HAS ANY.
        #
        # A service §4.5's scaffold renders has a broker account and no
        # contracts: `Common.Contracts` gains a record in the PR whose code
        # publishes or consumes it, never in the one that renders the service.
        # So a missing namespace is the ordinary early state rather than a
        # defect, and the grant it makes unusable is a write on an exchange
        # nothing declares.
        #
        # The vacuity this skip could hide is caught once, globally, below.
        for owned in sorted(owned_contracts(user, prefixes) & prefixes):
            # Read too: the publisher binds each contract to the interface exchange, which takes read on the source.
            for verb in ("configure", "write", "read"):
                if not matches(entry[verb], f"{owned}Anything"):
                    fail(f"{user}: {verb} does not cover its own contracts `{owned}`")

        # 4b. It may declare and bind every context its Messaging code names.
        for prefix in sorted(referenced[service]):
            for verb in ("configure", "read"):
                missing = next((r for r in probes(prefix, names) if not matches(entry[verb], r)), None)
                if missing:
                    fail(f"{user}: {verb} does not cover `{missing}`, in `{prefix}`, which its "
                         f"Messaging code names. Its consumer cannot declare or bind the exchange, "
                         f"and MassTransit retries the topology for ever, service healthy and silent")

        # 4c. It names no context nobody declares. No probe below is made of one, so the grant a removed service's
        #     contracts left behind would pass, and cover the first service to take the name (ADR-459).
        for verb in VERBS:
            for prefix in sorted(contexts_named(entry[verb]) - prefixes - owned_contracts(user, prefixes)):
                fail(f"{user}: {verb} names `{prefix}`, a context `Common.Contracts` does not declare")

    # The derivation's own subject, asserted once rather than per service. If
    # check 4 skipped EVERY service the `*-svc` -> `Common.Contracts.<Name>.V<n>:`
    # rule would be broken and nobody would hear about it; a single service
    # legitimately skipping it cannot hide that. Where no directory has a
    # context of its name, as on the empty platform, there is none to resolve.
    declared = any(prefix.startswith(f"Common.Contracts.{name}.V") for name in directories for prefix in prefixes)
    if declared and not any(owned_contracts(user, prefixes) & prefixes for user in services):
        fail(f"no service's account resolves to a namespace under Common.Contracts. "
             f"The `*{USER_SUFFIX}` naming convention this gate derives ownership "
             f"from is broken, and check 4 has been passing vacuously for all of "
             f"{services}")

    if failures:
        return report()

    # 5. #44'S PROPERTY, and the reason this is a gate rather than a comment.
    #    A service may not write another service's command endpoint, nor
    #    another context's contracts. What makes a peer's queue legitimate is
    #    the service's OWN source addressing it — the saga orchestrates
    #    Inventory and Payments, and that is visible in `Endpoints.cs` rather
    #    than asserted here.
    every_endpoint: set[str] = set()
    for sends, consumes in code.values():
        every_endpoint |= sends | consumes

    for user in services:
        entry = permissions[user]
        name = user[: -len(USER_SUFFIX)]
        service = next(k for k in directories if k.lower() == name)
        sends, _ = code[service]
        # A delay exchange republishes into its queue, so a foreign endpoint's derived names are its own.
        # A peer queue the source sends to is owed by check 1, and none of the names derived from it;
        # an exchange it sends to is owed by check 1b, which judges the read on it.
        for queue in sorted(every_endpoint):
            if queue.startswith(f"{name}-"):
                continue
            foreign = sorted(derived_names(queue) - sends - exchanges[service])
            for verb in ("configure", "write", "read"):
                resource = first_covered(entry[verb], foreign)
                if resource:
                    fail(f"{user}: {verb} COVERS `{resource}`, which is neither its own nor "
                         f"addressed by its source. Configure deletes it, write puts another "
                         f"service's business command on it, and read consumes it (#44)")

        for verb in ("configure", "write", "read"):
            resource = first_covered(entry[verb], BUILT_IN_EXCHANGES)
            if resource:
                fail(f"{user}: {verb} COVERS `{resource}`, a built-in exchange. No MassTransit topology uses one, "
                     f"and a write on the default exchange delivers to any queue by name (#44)")

        for prefix in sorted(prefixes - owned_contracts(user, prefixes)):
            if prefix == f"{INTERFACE_EXCHANGE.split(':')[0]}:":
                continue
            resource = first_covered(entry["write"], probes(prefix, names))
            if resource:
                fail(f"{user}: write COVERS `{resource}`, another context's contracts "
                     f"`{prefix}`. A service that can publish a peer's events can forge them")
            if prefix in referenced[service]:
                continue
            for verb in ("configure", "read"):
                resource = first_covered(entry[verb], probes(prefix, names))
                if resource:
                    fail(f"{user}: {verb} COVERS `{resource}`, in `{prefix}`, which its Messaging "
                         f"code never names. Configure deletes that exchange, and read binds a "
                         f"queue of its own to it and receives the context's events")

        # AND NOBODY ELSE'S PRIVATE VOCABULARY. `Common.Contracts` is the
        # published half; a service also owns messages nothing outside it ever
        # sends — §9.6's `*Expired` saga timeouts live in Ordering's own
        # Messaging namespace. Without this, granting Catalog
        # `Ordering.Infrastructure.Messaging:` passed every check above while
        # letting it forge a saga timeout, which is #44's own class of defect
        # one namespace over. Found by Copilot on PR #160 and reproduced before
        # it was believed.
        mine = private[next(k for k in directories if k.lower() == name)]
        for owner, prefix in sorted((owner, prefix) for owner, held in private.items() for prefix in held - mine):
            for verb in ("configure", "write", "read"):
                resource = first_covered(entry[verb], probes(prefix, names))
                if resource:
                    fail(f"{user}: {verb} COVERS `{resource}`, in {owner}'s private "
                         f"messaging vocabulary. Nothing outside that service declares, "
                         f"publishes or consumes those messages, and a peer that can is a "
                         f"peer that can forge or swallow a scheduled timeout (§9.6)")

    check_operator(definitions, permissions, code, prefixes, private, names)

    # Each example apart from the other and from the files given, which may be copies of it under the same name.
    # One answers an erasure request, so it goes with Privacy, and one goes with Ordering's picking queue.
    goes_with = ((RESPONDER_EXAMPLE, COMPLETIONS), (PICKING_EXAMPLE, PICKING))
    examples = [[OUTSIDE_EXAMPLE], *([path] for path, queue in goes_with if queue in every_endpoint or path.exists())]
    for paths in filter(None, (*examples, given)):
        check_outside(paths, users, code, prefixes, private, names)

    # 6. The two ways the broker's configuration reaches a container agree.
    check_fixture_matches_dockerfile()

    check_source_inputs_covers_reads()
    check_workflow_covers_inputs()
    return report()


def check_operator(
    definitions: dict,
    permissions: dict,
    code: dict,
    prefixes: set[str],
    private: dict,
    names: dict[str, set[str]]
) -> None:
    """The dead-letter operator's grant: dead letters and the endpoints they replay to, and nothing else."""
    account = next((user for user in definitions["users"] if user["name"] == OPERATOR), None)
    if account is None or OPERATOR not in permissions:
        fail(f"definitions.json declares no {OPERATOR} with permissions, the account "
             f"tools/dead-letters reaches the broker as")
        return
    if account.get("password_hash"):
        fail(f"{OPERATOR}: carries a password hash. It ships with none, so nothing logs in "
             f"as it until an operator sets one (tools/dead-letters/README.md)")

    entry = permissions[OPERATOR]
    endpoints = sorted(set().union(*(consumes for _, consumes in code.values())))
    # Somebody else's vocabulary, and the default exchange, whose write reaches every queue by name.
    foreign = [
        [f"{FRAMEWORK_PREFIX}ReceiveFault"],
        [INTERFACE_EXCHANGE],
        BUILT_IN_EXCHANGES,
        *(probes(prefix, names) for prefix in sorted(prefixes)),
        *(probes(prefix, names) for prefix in sorted(set().union(*private.values())))]
    for queue in endpoints:
        dead = [f"{queue}_error", f"{queue}_skipped"]
        for resource in dead:
            if not matches(entry["read"], resource):
                fail(f"{OPERATOR}: read does not cover `{resource}`, so the tool cannot inspect it")
        for resource in (queue, *dead):
            if not matches(entry["write"], resource):
                fail(f"{OPERATOR}: write does not cover `{resource}`, where a replay or a "
                     f"returned message lands")
        for resource in (queue, f"{queue}_delay"):
            if matches(entry["read"], resource):
                fail(f"{OPERATOR}: read COVERS `{resource}`, a live queue. The tool reads dead "
                     f"letters, and a read here is a consume of the endpoint's own work")
        foreign.append([f"{queue}_delay"])
        for resource in derived_names(queue):
            if matches(entry["configure"], resource):
                fail(f"{OPERATOR}: configure COVERS `{resource}`. The tool declares nothing, "
                     f"so it may delete nothing")
    for verb in ("configure", "write", "read"):
        for group in foreign:
            resource = first_covered(entry[verb], group)
            if resource:
                fail(f"{OPERATOR}: {verb} COVERS `{resource}`, which no dead-letter move needs")


def own_namespace(name: str) -> str:
    """`field-sales` -> `FieldSales.`, the namespace an outside service declares its own messages under."""
    return f"{''.join(part.capitalize() for part in name.split('-'))}."


def answers(entry: dict) -> bool:
    """Whether a grant is an erasure responder's: it reaches Privacy's exchange, or hears an erasure event."""
    erasure = [COMPLETIONS, *(f"{PRIVACY_CONTRACTS}{event}" for event in (*ERASURE_REQUESTS, ERASURE_CLOSE))]
    return any(first_covered(entry.get(verb) or "", erasure) for verb in VERBS)


def sends_picking(entry: dict) -> bool:
    """Whether a grant is a picking service's: any verb reaches the queue its commands go to."""
    return any(matches(entry.get(verb) or "", PICKING) for verb in VERBS)


def publishes_outside(name: str, entry: dict) -> bool:
    """Whether a grant publishes: it writes its own namespace, or the interface exchange a publish binds to."""
    own = f"{own_namespace(name)}Anything:Anything"
    return first_covered(entry.get("write") or "", [own, INTERFACE_EXCHANGE]) is not None


def outside_events(entry: dict, publishers: set[str]) -> set[str]:
    """Every exchange of another outside service that a grant names in full in `configure` or `read` (ADR-376).

    No type of an outside service is known, so a publisher's namespace says whose a name is. A name ends at `$`,
    or `--$` in its fault exchange, since no probe would find how far an open one reaches.
    """
    named = " ".join(re.sub(r"\\(.)", r"\1", entry.get(verb) or "") for verb in ("configure", "read"))
    tail = r"(?:\w+\.)*\w+:\w+(?:-\w+)*(?=(?:--)?\$)"
    return {event for publisher in publishers
            for event in re.findall(rf"(?<![\w.]){re.escape(own_namespace(publisher))}{tail}", named)}


def outside_grant(name: str, entry: dict, events: set[str]) -> dict[str, dict[str, str]]:
    """Every resource each verb is owed and what owes it, from what the grant itself says the service does.

    Reaching one resource of a part declares the part, so a part granted by halves is reported rather than read
    as a part the service does not have.
    """
    owed: dict[str, dict[str, str]] = {verb: {} for verb in VERBS}

    def owe(why: str, verbs: Sequence[str], resources) -> None:
        for verb in verbs:
            owed[verb].update(dict.fromkeys(resources, why))

    def named(event: str) -> bool:
        return any(matches(entry.get(verb) or "", event) for verb in ("configure", "read"))

    def hear(why: str, event: str) -> None:
        owe(why, ("configure", "read"), [event])
        owe(why, VERBS, [f"{FAULT_ROOT}--{event}--"])

    owe("running its own queues", VERBS, [*derived_names(f"{name}-anything"), f"{FRAMEWORK_PREFIX}ReceiveFault"])
    owe("running its own queues", ("configure", "write"), [FAULT_ROOT])

    requests = [f"{PRIVACY_CONTRACTS}{event}" for event in ERASURE_REQUESTS]
    erasure = {*requests, f"{PRIVACY_CONTRACTS}{ERASURE_CLOSE}"}
    if answers(entry):
        owe("answering an erasure request", VERBS, derived_names(f"{name}-privacy"))
        owe("answering an erasure request", ("configure", "write"), [COMPLETIONS])
        # A holder hears the request of each kind of subject it holds, and a grant naming neither owes the customer's.
        heard = [event for event in requests if named(event)] or requests[:1]
        for event in [*heard, *erasure - {*requests}]:
            hear("answering an erasure request", event)
    for event in filter(named, events - erasure):
        hear(f"consuming `{event}`", event)

    # Never read: the queue shares the exchange's name, and read there consumes what another picking service sent.
    if sends_picking(entry):
        owe("sending a picking service's commands", ("configure", "write"), [PICKING])

    # The interface exchange with it: the outbox stages an IIntegrationEvent alone, and its publish binds to that.
    own = f"{own_namespace(name)}Anything:Anything"
    if publishes_outside(name, entry):
        owe("publishing events of its own", VERBS, [own, f"{FAULT_ROOT}--{own}--"])
        owe("publishing events of its own", ("configure", "write"), [INTERFACE_EXCHANGE])
    return owed


def check_outside(
    paths: Sequence[Path],
    platform: set[str],
    code: dict,
    prefixes: set[str],
    private: dict,
    names: dict[str, set[str]]
) -> None:
    """Each file's accounts reach what their services take of the platform's, and nothing else of it (ADR-278)."""
    endpoints = set().union(*(sends | consumes for sends, consumes in code.values()))
    events = integration_events()
    if not events and has_contracts():
        fail("Common.Contracts: found no integration event — the pattern, not the source")
        return

    # Every name of the platform's, and one of nobody's for each shape a pattern can be too wide in.
    known = {
        f"{FRAMEWORK_PREFIX}Anything",
        f"{FRAMEWORK_PREFIX}ReceiveFault",
        FAULT_ROOT,
        fault_of("Elsewhere:"),
        "Elsewhere:Anything",
        "elsewhere-privacy",
        *BUILT_IN_EXCHANGES,
        *(f"{event}Anything" for event in events)}
    for queue in endpoints:
        known |= derived_names(queue)
    for prefix in prefixes | {f"{INTERFACE_EXCHANGE.split(':')[0]}:"} | set().union(*private.values()):
        known |= {*probes(prefix, names), *fault_probes(prefix, names)}

    files = []
    for path in paths:
        try:
            files.append((path, json.loads(read(path))))
        except (OSError, ValueError) as error:
            fail(f"{path.name}: cannot be read as a definitions file: {error}")

    taken = {user[: -len(USER_SUFFIX)] for user in platform if user.endswith(USER_SUFFIX)}
    # Every account's prefix before any grant is judged, or a file could name the queues of one given after it.
    given = {user["name"][: -len(USER_SUFFIX)] for _, definitions in files for user in definitions.get("users") or []
             if OUTSIDE_ACCOUNT.fullmatch(user["name"])}
    publishers = {entry["user"][: -len(USER_SUFFIX)] for _, definitions in files
                  for entry in definitions.get("permissions") or []
                  if OUTSIDE_ACCOUNT.fullmatch(entry["user"])
                  and publishes_outside(entry["user"][: -len(USER_SUFFIX)], entry)}
    for path, definitions in files:
        check_definitions_shape(definitions, path.name)
        accounts = {user["name"]: user for user in definitions.get("users") or []}
        grants = {entry["user"]: entry for entry in definitions.get("permissions") or []}
        if not accounts:
            fail(f"{path.name}: declares no account")
        for user in sorted(accounts.keys() ^ grants.keys()):
            fail(f"{path.name}: {user} has an account or a grant and not both")
        for user in sorted(accounts.keys() & grants.keys()):
            if not OUTSIDE_ACCOUNT.fullmatch(user):
                fail(f"{user}: is not `<service>{USER_SUFFIX}`, the service's name starting with a letter and "
                     f"holding lower-case letters, digits and hyphens")
                continue
            if accounts[user].get("tags"):
                fail(f"{user}: carries tags {accounts[user]['tags']}, and a service needs none")
            name = user[: -len(USER_SUFFIX)]
            for other in sorted(taken):
                if f"{name}-".startswith(f"{other}-") or f"{other}-".startswith(f"{name}-"):
                    fail(f"{user}: its `{name}-` and `{other}{USER_SUFFIX}`'s `{other}-` are one prefix, so "
                         f"one of the two accounts reaches the other's queues")
                elif own_namespace(name) == own_namespace(other):
                    fail(f"{user}: its messages and `{other}{USER_SUFFIX}`'s are both under "
                         f"`{own_namespace(name)}`, so either account publishes the other's events")
            taken.add(name)
            missing = {COMPLETIONS} - endpoints | {*ERASURE_REQUESTS, ERASURE_CLOSE} - names.get(
                PRIVACY_CONTRACTS,
                set())
            if missing and answers(grants[user]):
                fail(f"{path.name}: {user} answers erasure requests, and no source declares {sorted(missing)}. Move "
                     f"this gate's constants with the rename, or drop that part of the grant with Privacy")
                continue
            if PICKING not in endpoints and sends_picking(grants[user]):
                fail(f"{path.name}: {user} sends a picking service's commands, and no source declares `{PICKING}`. Move "
                     f"this gate's constant with the rename, or drop that part of the grant with Ordering")
                continue
            others = {f"{other}-{queue}" for other in (taken | given) - {name} for queue in ("anything", "privacy")}
            for other in given - {name}:
                foreign = f"{own_namespace(other)}Anything:Anything"
                others |= {foreign, f"{FAULT_ROOT}--{foreign}--"}
            heard = outside_events(grants[user], publishers - {name})
            probed = known | others | heard | {f"{event}Anything" for event in heard}
            check_outside_grant(user, outside_grant(name, grants[user], events | heard), grants[user], probed)
            if heard:
                check_heard_spelling(user, grants[user], heard, given - {name})


def check_heard_spelling(user: str, entry: dict, heard: set[str], others: set[str]) -> None:
    """A grant that hears is one `^(...)`, and spells another service's namespace only in a full event name (ADR-376)."""
    for verb in VERBS:
        pattern = entry.get(verb) or ""
        if not names_alone(pattern):
            fail(f"{user}: {verb} hears another outside service's event and is not one `^(...)` of names, `$`, `|`, "
                 f"groups and escaped dots, so it may reach events the grant does not name")
            continue
        rest = pattern.replace("\\.", ".")
        for event in sorted(heard, key=len, reverse=True):
            rest = rest.replace(f"{event}$", "").replace(f"{event}--$", "")
        for space in sorted(own_namespace(other)[:-1] for other in others):
            if re.search(rf"(?<![\w.]){re.escape(space)}(?!\w)", rest):
                fail(f"{user}: {verb} spells `{space}.` outside an event named in full, so it may reach events the "
                     f"grant does not name")


def names_alone(pattern: str) -> bool:
    """Whether a pattern is empty, or one `^(...)` group of names, so no branch of it is open on the left."""
    if not pattern:
        return True
    if not pattern.startswith("^(") or not NAMES_ALONE.fullmatch(pattern):
        return False
    depth = 0
    for index, character in enumerate(pattern):
        depth += {"(": 1, ")": -1}.get(character, 0)
        if character == ")" and depth == 0:
            return index == len(pattern) - 1
    return False


def check_outside_grant(user: str, owed: dict[str, dict[str, str]], entry: dict, known: set[str]) -> None:
    framework = {resource for resource in known if resource.startswith(FRAMEWORK_PREFIX)}
    for verb in VERBS:
        pattern = entry.get(verb) or ""
        for resource, why in sorted(owed[verb].items()):
            if not matches(pattern, resource):
                fail(f"{user}: {verb} does not cover `{resource}`, which {why} takes")
        # Every service declares and writes the framework's exchanges whole, and reads only its own faults.
        foreign = known - owed[verb].keys() - (set() if verb == "read" else framework)
        resource = first_covered(pattern, sorted(foreign))
        if resource:
            fail(f"{user}: {verb} COVERS `{resource}`, which nothing the grant is for takes")
            continue
        # A probe finds a pattern that is too wide. This finds one that names a resource nobody probed: a misspelt
        # or departed event, or a name made of the words of others (ADR-378).
        spelled = branches(pattern)
        if spelled is None:
            fail(f"{user}: {verb} cannot be compared with the names it is owed: spell it in names, `^`, `$`, `|`, "
                 f"groups and escaped dots alone")
            continue
        name = user[: -len(USER_SUFFIX)]
        strangers = sorted({branch for branch in spelled if not is_owed(branch, verb, name, owed[verb])})
        if strangers:
            fail(f"{user}: {verb} names `{'`, `'.join(strangers)}`, which is nothing the grant is for. A platform "
                 f"event is named as `Common.Contracts` declares it, and the service's own queues and messages by prefix")


def branches(pattern: str) -> list[str] | None:
    """Every name a pattern of names, `^`, `$`, `|`, groups and escaped dots spells; None for any other pattern."""
    tokens = SPELLED.findall(pattern)
    if "".join(tokens) != pattern:
        return None

    def alternation(index: int) -> tuple[list[str], int]:
        done, open_ = [], [""]
        while index < len(tokens) and tokens[index] != ")":
            token = tokens[index]
            index += 1
            if token == "|":
                done, open_ = done + open_, [""]
                continue
            tails = ["." if token == "\\." else token]
            if token == "(":
                tails, index = alternation(index)
                index += 1
            open_ = [head + tail for head in open_ for tail in tails]
        return done + open_, index

    return alternation(0)[0] if pattern else []


def contexts_named(pattern: str) -> set[str]:
    """Each `Common.Contracts.<Context>.V<n>:` prefix a pattern of names spells, its faults' included."""
    return {prefix for name in branches(pattern) or ()
            for prefix in re.findall(r"\bCommon\.Contracts\.\w+\.V\d+:", name)}


def is_owed(branch: str, verb: str, name: str, owed: dict[str, str]) -> bool:
    """Whether a branch is under a prefix that is the service's own, or is one owed name, whole."""
    if not branch.startswith("^"):
        return False
    body = branch[1:]
    own = own_namespace(name)
    prefixes = [f"{name}-"]
    if f"{own}Anything:Anything" in owed:
        prefixes += [own, f"{FAULT_ROOT}--{own}"]
    # Every service declares and writes the framework's exchanges whole, and reads only its own faults.
    if verb != "read":
        prefixes.append(FRAMEWORK_PREFIX)
    return body.startswith(tuple(prefixes)) or body.endswith("$") and body[:-1] in owed


# A builder alone is not the broker's: a fixture that builds a stub service's
# image while pulling a stock broker would otherwise be excused from mapping
# the configuration its own broker never loads. The chain has to name §14.1's
# context, and it is read within one statement, so a builder elsewhere in the
# file cannot stand in for this one.
BUILDER = re.compile(r"\bnew\s+ImageFromDockerfileBuilder\s*\(")
BROKER_CONTEXT = re.compile(
    r"\bWithDockerfileDirectory\s*\(\s*BrokerContextPath\s*\(\s*\)\s*\)")

# A tagged broker image is the stock route, whatever else the file builds: one
# fixture may hold both routes, and its builder cannot excuse the stock image
# from mapping the configuration. The tag is a literal or the Dockerfile's base,
# read through ComposeImage.BaseOf, found wherever the code passes it on.
STOCK_IMAGE = re.compile(r'"rabbitmq:|\bComposeImage\s*\.\s*BaseOf\s*\(\s*"rabbitmq"\s*\)')

# A mapping of one file from the broker's context into a directory, in either
# spelling Testcontainers has given it: FileInfo and a string before 4.17,
# FilePath.Of and DirectoryPath.Of after. Reading one only would be a fixture
# that maps, read as one that maps nothing.
MAPPING = re.compile(
    r'WithResourceMapping\(\s*(?:new\s+FileInfo|FilePath\s*\.\s*Of)\(\s*'
    r'Path\.Combine\(\s*BrokerContextPath\(\),\s*"([^"]+)"\)\),\s*'
    r'(?:DirectoryPath\s*\.\s*Of\(\s*)?"([^"]+)"')


def _string_end(text: str, start: int) -> int:
    """The index just past the literal opening at `start`."""
    limit = len(text)
    i = start
    verbatim = False
    while i < limit and text[i] in "@$":
        verbatim = verbatim or text[i] == "@"
        i += 1
    opening = 0
    while i < limit and text[i] == '"':
        opening += 1
        i += 1
    if opening >= 3:
        # A raw literal ends on a run of quotes at least as long as its own.
        run = 0
        while i < limit:
            run = run + 1 if text[i] == '"' else 0
            i += 1
            if run >= opening:
                return i
        return limit
    if opening != 1:
        return i
    while i < limit:
        if text[i] == "\\" and not verbatim:
            i += 2
        elif text[i] != '"':
            i += 1
        elif verbatim and i + 1 < limit and text[i + 1] == '"':
            i += 2
        else:
            return i + 1
    return limit


def _char_end(text: str, start: int) -> int:
    """The index just past the char literal opening at `start`."""
    limit = len(text)
    i = start + 1
    while i < limit:
        if text[i] == "\\":
            i += 2
        elif text[i] == "'":
            return i + 1
        else:
            i += 1
    return limit


def _opens_string(text: str, start: int) -> bool:
    """Whether the `@` or `$` at `start` prefixes a literal."""
    i = start
    while i < len(text) and text[i] in "@$":
        i += 1
    return i < len(text) and text[i] == '"'


# Cached because one run asks for the same files several times, and the suite makes one run per case.
@functools.cache
def code_only(text: str, *, keep_strings: bool = True) -> str:
    """The fixture with its comments dropped, and its literals on request.

    The mapping regex reads the container paths out of a literal and needs
    them kept; a search for a call wants them masked, because a literal
    spelling a call out is not one. The scan runs left to right because a
    pattern cannot tell a char literal from the start of a string: a lone
    quote inside one opens a string that runs to the next quote in the file,
    and inverts which half of it counts as code.
    """
    out = []
    limit = len(text)
    i = held = 0
    while i < limit:
        here = text[i]
        if here == "/" and i + 1 < limit and text[i + 1] in "/*":
            if text[i + 1] == "/":
                end = text.find("\n", i)
                end = limit if end < 0 else end
            else:
                end = text.find("*/", i + 2)
                end = limit if end < 0 else end + 2
            out.append(text[held:i])
            out.append(" ")
            i = held = end
        elif here == "'":
            end = _char_end(text, i)
            out.append(text[held:i])
            # Masked either way: nothing reads a char literal's content, and a
            # quote inside one is what breaks a pattern that tries.
            out.append("' '")
            i = held = end
        elif here == '"' or (here in "@$" and _opens_string(text, i)):
            end = _string_end(text, i)
            out.append(text[held:i])
            out.append(text[i:end] if keep_strings else '""')
            i = held = end
        else:
            i += 1
    out.append(text[held:])
    return "".join(out)


def builds_the_broker(code: str) -> bool:
    """Whether one statement builds §14.1's image from its own context."""
    for match in BUILDER.finditer(code):
        end = code.find(";", match.end())
        statement = code[match.end():end if end >= 0 else len(code)]
        if BROKER_CONTEXT.search(statement):
            return True
    return False


def broker_fixtures() -> list[Path]:
    """Every test file that starts a broker, found by what it constructs."""
    return sorted(
        path for path in TESTS.rglob("*.cs")
        if BROKER_CONTAINER.search(code_only(read(path), keep_strings=False)))


def check_fixture_matches_dockerfile() -> None:
    """The configuration files reach the broker two ways; they must agree.

    §14.1's image COPYs the definitions and the configuration into place, and
    a fixture that maps them onto the stock image instead carries a second
    copy of those paths (ADR-036). Drift between the two does not fail
    loudly: the broker boots with none of the definitions, and the suite
    passes against a default account holding every permission — green, and
    testing nothing. A fixture that neither maps nor builds is that same
    broker, so it fails here rather than passing for want of a mapping.
    """
    dockerfile = read(DOCKERFILE)

    declared = len(re.findall(r"^COPY\b", dockerfile, re.M))
    copies = dict(re.findall(r"^COPY\s+(\S+)\s+(\S+)\s*$", dockerfile, re.M))
    if not copies:
        fail("Dockerfile: no COPY lines found — the pattern, not the file")
        return
    if len(copies) != declared:
        fail(f"Dockerfile: {declared} COPY line(s) and {len(copies)} read — the "
             f"pattern, not the file. A line it cannot parse is a file nothing "
             f"asks a fixture to map")
        return

    fixtures = broker_fixtures()
    if not fixtures:
        fail(f"tests/: no file constructs a broker — the search, not the tree. "
             f"Check 6 has no subject and would otherwise report a pass over nothing")
        return

    mapping = {}
    for path in fixtures:
        name = path.relative_to(ROOT).as_posix()
        raw = read(path)
        text = code_only(raw)
        mapped = dict(MAPPING.findall(text))
        if mapped:
            mapping[name] = mapped
        elif not builds_the_broker(code_only(raw, keep_strings=False)):
            fail(f"{name}: maps none of the broker's configuration and builds no "
                 f"image from its context either, so its broker starts with none of "
                 f"the definitions — no vhost, no per-service account, nothing to "
                 f"enforce")
        elif STOCK_IMAGE.search(text):
            fail(f"{name}: starts the stock broker image and maps none of the "
                 f"broker's configuration. The image it builds elsewhere does not "
                 f"reach that route, so its broker starts with none of the definitions")

    if not mapping:
        fail(f"no fixture under tests/ maps the broker's configuration. Either every "
             f"one of them now builds the image — in which case ADR-036's stock-image "
             f"route is gone — or this pattern went stale")
        return

    for name, mapped in sorted(mapping.items()):
        for source, target in sorted(copies.items()):
            if source not in mapped:
                fail(f"Dockerfile COPYs `{source}` into the broker image and {name} "
                     f"does not map it. That fixture runs the STOCK image, so a file "
                     f"only the Dockerfile carries is a file its broker does not have")
                continue
            # WithResourceMapping names the directory and keeps the file's own
            # name, so the path it lands at is rebuilt rather than trimmed off
            # the Dockerfile's: a COPY that renames is drift the directory alone
            # cannot show.
            want = mapped[source].rstrip("/") + "/" + source.rsplit("/", 1)[-1]
            if want != target:
                fail(f"`{source}`: the Dockerfile puts it at `{target}` and {name} "
                     f"puts it at `{want}`. One of the two brokers is not reading it")

        for source in sorted(set(mapped) - set(copies)):
            fail(f"{name} maps `{source}` and the Dockerfile does not COPY it, so the "
                 f"Compose broker and that test broker disagree about what they hold")


def check_source_inputs_covers_reads() -> None:
    """SOURCE_INPUTS against the reads it claims to enumerate, not the workflow.

    `deploy/canary/canary.py` declared two paths and opened three with its
    trigger assertion green throughout: a list can only be checked for entries
    it already contains, so a read nobody declared is invisible from both
    sides. The subject here is this file's own source.
    """
    source = read(Path(__file__))

    reads = set()
    for match in re.findall(r'ROOT(?:\s*/\s*"[A-Za-z0-9._-]+")+', source):
        segments = re.findall(r'"([A-Za-z0-9._-]+)"', match)
        if segments:
            reads.add("/".join(segments))

    for problem in workflow_paths.check_reads_declared(
        reads,
        SOURCE_INPUTS + ["deploy/compose/rabbitmq", WORKFLOW_PATH],
        reader="check_permissions.py",
        label=WORKFLOW.name
    ):
        fail(problem)


def check_workflow_covers_inputs() -> None:
    for problem in workflow_paths.check_workflow_covers_inputs(
        WORKFLOW,
        SOURCE_INPUTS + ["deploy/compose/rabbitmq", WORKFLOW_PATH],
        reader="check_permissions.py"
    ):
        fail(problem)


def report() -> int:
    if failures:
        print("broker permission gate: FAILED", file=sys.stderr)
        for message in failures:
            print(f"  - {message}", file=sys.stderr)
        return 1
    print("broker permission gate: OK")
    return 0


if __name__ == "__main__":
    sys.exit(main([Path(argument) for argument in sys.argv[1:]]))
