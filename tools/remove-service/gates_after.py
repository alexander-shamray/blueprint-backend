#!/usr/bin/env python3
"""The gates that judge the tree a removal left: each passes on it, then fails on a mistake planted for it (ADR-447).

Run after remove_service.py in a throwaway tree, then with --charts (Helm 3) and, once built, --built and --containers.
"""

from __future__ import annotations

import argparse
import contextlib
import json
import os
import re
import shutil
import subprocess
import sys
from collections.abc import Callable, Iterator
from dataclasses import dataclass
from pathlib import Path

CI = ".github/workflows/ci.yml"
LAST_SHARD = re.compile(rb"- shard: \S+\s+selects: (?:>-\s+)?")
PLANTED = "src/Services/Planted"
PIPELINE = ".github/pipeline-gate/pipeline_gate.py"
MESSAGING = ".github/messaging-gate"
REMOVED_HOSTS = f"{MESSAGING}/removed.txt"
DOMAIN_NAMES = ".github/domain-name-gate/domain_name_gate.py"
CHAPTER = "docs/backend-architecture/01-planted.md"
OBSERVABILITY = "deploy/observability/check.py"
RULES = "deploy/observability/alerts/platform-alerts.yaml"
SLO_JOURNEY = "deploy/observability/slo/journey.js"
VERDICT = "deploy/observability/slo/verdict.js"
SCENARIO = "tools/game-day/scenarios/planted.py"
GATEWAY_UNIT = "deploy/compose/services/gateway.yml"
ROUTE_FILE = "src/Gateway/Gateway.Api/appsettings.json"
PLANTED_ROUTE = b"""
      "planted": {
        "ClusterId": "planted",
        "Match": { "Path": "/api/v1/planted/{**catch-all}" },
        "AuthorizationPolicy": "authenticated",
        "RateLimiterPolicy": "authenticated",
        "Transforms": [ { "PathRemovePrefix": "/api" } ]
      },"""
BFF = "src/BFF/Web.Bff/Web.Bff.csproj"
REALM_GATE = "deploy/keycloak"
REALM = "deploy/compose/keycloak/realm-export.json"
CANARY = "deploy/canary/canary.py"
DESCRIPTORS = "deploy/canary/deployables"
GATEWAY_CHART = "deploy/helm/gateway/values.yaml"
LIBRARY_PARTS = "deploy/helm/common/templates/_parts.tpl"
SIMULATOR = "deploy/compose/planted-simulator"
HOST_TABLE = "src/Composite/Platform.Composite/HostTable.cs"
COMPOSITE_FORM = "deploy/compose/docker-compose.composite.yml"
LICENCES = ".github/licence-gate"
BFF_IMAGE = "src/BFF/Web.Bff/Dockerfile"
MAIN_RED = ".github/workflows/main-red.yml"
PIN_AGE = ".github/pin-age"
GAME_DAYS = "tools/game-day"
CLUSTER = "tools/cluster"
DECLARED = ".github/declared-reference-gate/declared_reference_gate.py"
IMAGE_MIRROR = "deploy/compose/images/Dockerfile"
REDIS_USERS = "deploy/compose/redis/users.conf"
BROKER = "deploy/compose/rabbitmq"
BROKER_ACCOUNTS = f"{BROKER}/definitions.json"
PLANTED_CONSUMER = "src/BFF/Web.Bff/Messaging/Planted.cs"
RECIPES = "deploy/compose/README.md"
DATA_MAP = "docs/personal-data.md"
PLANTED_RECORD = "artifacts/bin/Platform.IntegrationTests/release/Contracts/Planted/contract-shapes.json"
STORE_SNAPSHOT = "src/BFF/Web.Bff.Persistence/Migrations/BffDbContextModelSnapshot.cs"
SCAN = ".github/secret-scan/secret_scan.py"
SCAN_ENTRIES = ".github/secret-scan/allowed/deploy.txt"
PLANTED_RULE = b"""
      - alert: Planted
        expr: planted_refused_total > 0
        annotations:
          runbook_url: docs/runbooks/outbox-broker.md
"""


@contextlib.contextmanager
def a_service_nobody_wired(root: Path) -> Iterator[None]:
    """A service with an image, as a render leaves it before anybody edits ci.yml."""
    image = root / PLANTED / "Planted.Api" / "Dockerfile"
    image.parent.mkdir(parents=True)
    try:
        image.write_text("FROM scratch\n", encoding="utf-8")
        yield
    finally:
        shutil.rmtree(root / PLANTED)


@contextlib.contextmanager
def a_chapter_that_names_a_service(root: Path) -> Iterator[None]:
    """A service, and a chapter that names it with no marker."""
    chapter = root / CHAPTER
    with a_service_nobody_wired(root):
        try:
            chapter.write_text("# Planted\n\nThe Planted service.\n", encoding="utf-8")
            yield
        finally:
            chapter.unlink(missing_ok=True)


@contextlib.contextmanager
def the_last_shard_without(root: Path, name: bytes) -> Iterator[None]:
    """The last shard leaving out the tests under `name`."""
    workflow = root / CI
    before = workflow.read_bytes()
    opens = list(LAST_SHARD.finditer(before))
    if not opens:
        raise ValueError(f"{CI} holds no shard to plant a mistake in")
    at = opens[-1].end()
    try:
        workflow.write_bytes(before[:at] + b"FullyQualifiedName!~" + name + b"&" + before[at:])
        yield
    finally:
        workflow.write_bytes(before)


def an_exclusion_nobody_selects(root: Path) -> contextlib.AbstractContextManager[None]:
    """The last shard leaving out a namespace that has no shard, as a cut that forgot one would."""
    return the_last_shard_without(root, b"Planted.")


@contextlib.contextmanager
def an_alert_nothing_feeds(root: Path) -> Iterator[None]:
    """A loaded rule over a metric no source publishes, as a cut that forgot a removed service's alert would leave."""
    rules = root / RULES
    before = rules.read_bytes()
    try:
        rules.write_bytes(before + PLANTED_RULE)
        yield
    finally:
        rules.write_bytes(before)


def a_pin_in_no_file(root: Path) -> contextlib.AbstractContextManager[None]:
    """A pin whose file is gone, as a cut that took the cluster run alone would leave."""
    pin = b'\n    Pin("Planted", "tools/planted.py", HELM, newest_release("helm/helm")),'
    return written_after(root, f"{PIN_AGE}/pin_age.py", b"PINS = [", pin)


def values_for_no_release(root: Path) -> contextlib.AbstractContextManager[None]:
    """The cluster run stating values for a release that is gone, as a cut that forgot them would leave."""
    return written_after(root, f"{CLUSTER}/releases.json", b"{", b'\n  "planted-api": {},')


def a_workflow_nobody_has(root: Path) -> contextlib.AbstractContextManager[None]:
    """A workflow that is gone still watched on main, as a cut that took the file alone would leave."""
    return written_after(root, MAIN_RED, b"    workflows:", b"\n      - Planted")


@contextlib.contextmanager
def a_game_day_without_its_runbook(root: Path) -> Iterator[None]:
    """A script whose runbook is not there, as a cut that deleted the runbook alone would leave."""
    scenario = root / SCENARIO
    try:
        scenario.write_text('ALERT = "Planted"\n', encoding="utf-8")
        yield
    finally:
        scenario.unlink(missing_ok=True)


@contextlib.contextmanager
def rewritten(root: Path, relative: str, old: bytes, new: bytes) -> Iterator[None]:
    """A file with every `old` in it replaced."""
    path = root / relative
    before = path.read_bytes()
    if old not in before:
        raise ValueError(f"{relative} holds no {old.decode()!r} to plant a mistake at")
    try:
        path.write_bytes(before.replace(old, new))
        yield
    finally:
        path.write_bytes(before)


@contextlib.contextmanager
def written_after(root: Path, relative: str, anchor: bytes, mistake: bytes) -> Iterator[None]:
    """The mistake written into a file, once, straight after the anchor."""
    path = root / relative
    before = path.read_bytes()
    kept, found, rest = before.partition(anchor)
    if not found:
        raise ValueError(f"{relative} holds no {anchor.decode()!r} to plant a mistake after")
    try:
        path.write_bytes(kept + found + mistake + rest)
        yield
    finally:
        path.write_bytes(before)


@contextlib.contextmanager
def a_host_that_is_not_gone(root: Path) -> Iterator[None]:
    """A line for a service with no row, as one left behind when the row was deleted would be."""
    path = root / REMOVED_HOSTS
    before = path.read_bytes() if path.exists() else None
    try:
        path.write_bytes((before or b"") + b"Planted\n")
        yield
    finally:
        path.write_bytes(before) if before is not None else path.unlink()


def a_shard_that_leaves_a_project_out(root: Path) -> contextlib.AbstractContextManager[None]:
    """The last shard leaving out the shared suites, as a cut that took a name too many would."""
    return the_last_shard_without(root, b"Common.")


def a_load_on_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """The SLO run asking for a path no route serves, as a cut that forgot the journey would leave."""
    return written_after(root, SLO_JOURNEY, b"\n", b"export const PLANTED = '/api/v1/planted/things';\n")


def a_verdict_that_passes_anything(root: Path) -> contextlib.AbstractContextManager[None]:
    """The SLO run's verdict calling every row met, a missing series among them."""
    return written_after(root, VERDICT, b"export function rowBreach(row, value) {", b"\n    return null;")


def a_wait_on_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """The gateway waiting for a service no unit defines, as a cut that forgot the wait would leave."""
    return written_after(root, GATEWAY_UNIT, b"depends_on:", b"\n      planted-api: { condition: service_started }")


def a_client_of_nobody(root: Path) -> contextlib.AbstractContextManager[None]:
    """Shipping's realm client where Shipping is gone, or a second one where it is not."""
    return written_after(root, REALM, b'"clients": [', b'\n    { "clientId": "shipping-worker" },')


def a_grant_of_nobody(root: Path) -> contextlib.AbstractContextManager[None]:
    """The BFF's realm client where its last hop is gone, or a second one where it is not (ADR-455)."""
    return written_after(root, REALM, b'"clients": [', b'\n    { "clientId": "web-bff" },')


def a_credential_nobody_presents(root: Path) -> contextlib.AbstractContextManager[None]:
    """A release declaring a grant its host attaches nowhere, as a cut that forgot the descriptor would leave."""
    declared = b'"capabilities": ["clientCredentials"]'
    return rewritten(root, f"{DESCRIPTORS}/gateway.json", b'"capabilities": []', declared)


def an_image_nobody_runs(root: Path) -> contextlib.AbstractContextManager[None]:
    """The mirror naming an image no Compose file pins, as a cut that took the service alone would leave."""
    return written_after(root, IMAGE_MIRROR, b" AS redis", b"\nFROM planted/store:1.0 AS planted")


@contextlib.contextmanager
def a_simulator_nobody_starts(root: Path) -> Iterator[None]:
    """A simulator whose unit is gone, as a cut that forgot its directory would leave."""
    simulator = root / SIMULATOR
    simulator.mkdir()
    try:
        yield
    finally:
        simulator.rmdir()


@contextlib.contextmanager
def a_release_of_nothing(root: Path) -> Iterator[None]:
    """A descriptor whose chart and source are gone, as a cut that forgot the descriptor would leave."""
    descriptor = root / DESCRIPTORS / "planted-api.json"
    entry = json.loads((root / DESCRIPTORS / "gateway.json").read_text(encoding="utf-8"))
    entry.update(serviceName="Planted.Api", chart="planted", source=PLANTED)
    try:
        descriptor.write_text(json.dumps(entry), encoding="utf-8")
        yield
    finally:
        descriptor.unlink(missing_ok=True)


def a_peer_nobody_deploys(root: Path) -> contextlib.AbstractContextManager[None]:
    """The gateway's fence open to a workload no chart renders, as a cut that forgot the peer would leave."""
    return written_after(root, GATEWAY_CHART, b"egressTo:", b"\n    - { workload: planted-api, port: http }")


def a_part_that_is_gone(root: Path) -> contextlib.AbstractContextManager[None]:
    """The library chart listing a part whose file is not there, as a cut that forgot the list would leave."""
    return written_after(root, LIBRARY_PARTS, b'{{- define "commerce.parts.config" -}}', b"\nplanted")


def a_route_to_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """A route whose cluster is not there, as a cut that forgot the route would leave."""
    return written_after(root, ROUTE_FILE, b'"Routes": {', PLANTED_ROUTE)


def a_contract_nobody_serves(root: Path) -> contextlib.AbstractContextManager[None]:
    """The BFF linking a .proto that is not there, as a cut that forgot the link would leave."""
    link = b'\n    <Protobuf Include="..\\..\\Services\\Planted\\planted.proto" GrpcServices="Client" />'
    return written_after(root, BFF, b"<ItemGroup>", link)


def a_row_after_the_last(root: Path) -> contextlib.AbstractContextManager[None]:
    """The composite host's last row with a comma after it, as a cut that took the row below it would leave."""
    return rewritten(root, HOST_TABLE, b"GatewayApi::Program.Build)", b"GatewayApi::Program.Build),")


def a_user_granted_everything(root: Path) -> contextlib.AbstractContextManager[None]:
    """A Redis user whose rules are not the platform's, which the suites that prove those rules never try."""
    return written_after(root, REDIS_USERS, b"outside/*.conf", b"\nuser planted-svc on ~Planted.Api:* +@all")


def a_grant_cut_too_far(root: Path) -> contextlib.AbstractContextManager[None]:
    """The BFF's broker account without its own queues, as a cut that took part of its grant would leave."""
    return written_after(root, BROKER_ACCOUNTS, b'"configure": "^(bff-', b"planted-")


def a_connection_to_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """The composite form giving a host a database nothing migrates, as a cut that forgot the line would leave."""
    line = b"\n      Hosts__planted-api__ConnectionStrings__" + b'Planted: "Server=sql;Database=Planted"'
    return written_after(root, COMPOSITE_FORM, b"    environment:", line)


def a_context_nobody_hears(root: Path) -> contextlib.AbstractContextManager[None]:
    """The BFF's broker account heard on a context its bus never names, as a cut that forgot the grant would leave."""
    context = b"Common\\\\.Contracts\\\\.Inventory\\\\.V1:|"
    return written_after(root, BROKER_ACCOUNTS, b'"configure": "^(bff-|', context)


def a_grant_without_the_framework(root: Path) -> contextlib.AbstractContextManager[None]:
    """Every broker account without MassTransit's own exchanges, as a cut that took part of a grant would leave."""
    return rewritten(root, BROKER_ACCOUNTS, b"|MassTransit:)", b"|planted:)")


@contextlib.contextmanager
def an_event_the_bff_still_hears(root: Path) -> Iterator[None]:
    """A consumer left behind in the BFF, of an event whose line says that none is (ADR-456)."""
    path, consumer = root / REMOVED_HOSTS, root / PLANTED_CONSUMER
    before = path.read_bytes() if path.exists() else None
    line = b"Web.Bff consumes PersonalDataDeleteRequested\n"
    try:
        consumer.write_text(
            "e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>(context);\n",
            encoding="utf-8")
        if line not in (before or b""):
            path.write_bytes((before or b"") + line)
        yield
    finally:
        consumer.unlink(missing_ok=True)
        path.write_bytes(before) if before is not None else path.unlink(missing_ok=True)


def a_table_nobody_maps(root: Path) -> contextlib.AbstractContextManager[None]:
    """The BFF's model snapshot with a table of another name, as a cut that missed one of its entities would leave."""
    return rewritten(root, STORE_SNAPSHOT, b'b.ToTable("InboxMessages", "bff")', b'b.ToTable("Planted", "bff")')


@contextlib.contextmanager
def a_record_of_no_contract(root: Path) -> Iterator[None]:
    """The record of a contract that is gone, as a cut that took the contract alone would leave."""
    path = root / PLANTED_RECORD
    made = [parent for parent in (path.parent, path.parent.parent) if not parent.exists()]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text('{"Common.Contracts.Planted.V1.PlantedHappened": {}}', encoding="utf-8")
    try:
        yield
    finally:
        path.unlink()
        for parent in made:
            parent.rmdir()


def a_window_nobody_keeps(root: Path) -> contextlib.AbstractContextManager[None]:
    """The map of personal data naming a window its type lacks, as a cut that missed a row would leave."""
    return written_after(root, DATA_MAP, b"under `RetentionPolicy.InboxWindow`", b", `RetentionPolicy.Planted`")


def an_image_of_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """A Dockerfile publishing a project that is gone, as the scaffold's template did after Catalog's removal."""
    return written_after(root, BFF_IMAGE, b"# syntax=", b"planted\nRUN dotnet publish src/Planted.csproj\n#")


def a_recipe_of_nobody(root: Path) -> contextlib.AbstractContextManager[None]:
    """A host-run recipe with no entry in the allow-list, as a cut that took the entry alone would leave."""
    recipe = b"\nexport ConnectionStrings__RabbitMq='amqp://planted-svc:" + b"local-dev-planted@localhost:5672'"
    return written_after(root, RECIPES, b"```bash", recipe)


def an_entry_for_nothing(root: Path) -> contextlib.AbstractContextManager[None]:
    """An entry whose literal is gone, as a cut that took the recipe alone would leave."""
    entry = f"{RECIPES} | credential-assignment | 000000000000 | A recipe that is gone, kept by nobody.\n".encode()
    return written_after(root, SCAN_ENTRIES, b"# covers: deploy/\n", entry)


@contextlib.contextmanager
def a_broker_account_of_nobody(root: Path) -> Iterator[None]:
    """A broker account whose service is gone, as a cut that forgot the account would leave."""
    path = root / BROKER_ACCOUNTS
    before = path.read_bytes()
    definitions = json.loads(before)
    definitions["users"].append({"name": "planted-svc", "password_hash": "", "tags": []})
    definitions["permissions"].append({"user": "planted-svc", "vhost": "/", "configure": "", "write": "", "read": ""})
    try:
        path.write_text(json.dumps(definitions), encoding="utf-8")
        yield
    finally:
        path.write_bytes(before)


@dataclass(frozen=True)
class Gate:
    """A gate's command, the mistake planted for it, and what it has to say about that one."""

    command: tuple[str, ...]
    plant: Callable[[Path], contextlib.AbstractContextManager[None]]
    refusal: str
    program: tuple[str, ...] = (sys.executable, "-X", "utf8")
    # What a removal may have taken whole, and the gate with it; the gate is asked wherever this is.
    subject: str = "."


GATES = (
    Gate((PIPELINE, "filters"), a_service_nobody_wired, f"{PLANTED} is matched by no filter"),
    Gate((PIPELINE, "images"), a_service_nobody_wired, f"{PLANTED}/Planted.Api/Dockerfile is built by no entry"),
    Gate((PIPELINE, "alerts"), a_workflow_nobody_has, "watches 'Planted', which no workflow is named"),
    Gate(
        ("-m", "unittest", "discover", "-s", PIN_AGE, "-k", "found_in_this_checkout"),
        a_pin_in_no_file,
        "tools/planted.py was not read"),
    Gate((PIPELINE, "shards"), an_exclusion_nobody_selects, "excludes Planted., which no shard"),
    Gate((f"{MESSAGING}/messaging_gate.py", "check"), a_host_that_is_not_gone, "removed.txt says Planted is gone"),
    Gate(
        (f"{MESSAGING}/messaging_gate.py", "check"),
        an_event_the_bff_still_hears,
        "Web.Bff consumes PersonalDataDeleteRequested by §3.2 alone"),
    Gate(("-m", "unittest", "discover", "-s", MESSAGING), a_host_that_is_not_gone, "removed.txt says Planted is gone"),
    Gate(
        ("-m", "unittest", "discover", "-s", ".github/pipeline-gate", "-k", "real_shards", "-k", "documents_tests_read"),
        a_shard_that_leaves_a_project_out,
        "Common.Infrastructure.Tests.csproj"),
    Gate((DOMAIN_NAMES, "check"), a_chapter_that_names_a_service, f"{CHAPTER}:3 names Planted"),
    Gate((OBSERVABILITY,), an_alert_nothing_feeds, "Planted: reads `planted_refused_total`, which no C# instrument"),
    Gate((OBSERVABILITY,), a_load_on_nothing, "slo/journey.js asks for /api/v1/planted/things, which no route"),
    Gate(
        ("--test", "deploy/observability/slo/*.test.js"),
        a_verdict_that_passes_anything,
        "measured 0.2500, limit 0.1",
        ("node", "--test-reporter=tap")),
    Gate(
        # Of the three left out, one waits out real grace periods and two read Ordering's scenarios alone.
        ("-m", "unittest", "discover", "-s", GAME_DAYS, "-p", "test_[!s]*.py"),
        a_game_day_without_its_runbook,
        "scenarios/planted.py: no runbook of that name",
        subject=GAME_DAYS),
    Gate(("-m", "unittest", "discover", "-s", CLUSTER), values_for_no_release, "planted-api", subject=CLUSTER),
    Gate((f"{REALM_GATE}/realm_check.py", "check", "--kind", "local"), a_client_of_nobody, "'shipping-worker'"),
    Gate(("-m", "unittest", "discover", "-s", REALM_GATE), a_client_of_nobody, "'shipping-worker'"),
    Gate((f"{REALM_GATE}/realm_check.py", "check", "--kind", "local"), a_grant_of_nobody, "'web-bff'"),
    Gate((f"{BROKER}/check_permissions.py",), a_broker_account_of_nobody, "planted-svc: has broker permissions and no"),
    Gate((f"{BROKER}/check_permissions.py",), a_grant_without_the_framework, "bff-svc: configure does not cover"),
    Gate(
        (f"{BROKER}/check_permissions.py",),
        a_context_nobody_hears,
        "`Common.Contracts.Inventory.V1:`"),
    Gate((f"{BROKER}/run_suite.py",), a_broker_account_of_nobody, "planted-svc: has broker permissions and no"),
    Gate(
        ("-m", "unittest", "discover", "-s", LICENCES, "-k", "projects_that_exist"),
        an_image_of_nothing,
        "src/Planted.csproj"),
    Gate((SCAN,), a_recipe_of_nobody, f"{RECIPES}:"),
    Gate((SCAN,), an_entry_for_nothing, f"`{RECIPES}` no longer matches"),
    Gate((CANARY, "check"), a_release_of_nothing, "workloads.planted-api.chart is 'planted', which is not a chart"),
    Gate(
        ("-m", "unittest", "discover", "-s", "deploy/canary"),
        a_release_of_nothing,
        "workloads.planted-api.chart is 'planted', which is not a chart"),
    Gate(
        ("-m", "unittest", "discover", "-s", "deploy/compose/images"),
        a_simulator_nobody_starts,
        f"{SIMULATOR} is started by no Compose file"),
    Gate(
        ("-m", "unittest", "discover", "-s", "deploy/compose/images"),
        an_image_nobody_runs,
        "planted/store"),
    Gate(
        ("compose", "-f", "deploy/compose/docker-compose.yml", "config", "-q"),
        a_wait_on_nothing,
        "planted-api",
        ("docker",)),
)

# Apart, since it renders with Helm 3 under Bash, which the rest of the gates do without.
CHART_GATES = (
    Gate(
        ("deploy/helm/smoke.sh",),
        a_peer_nobody_deploys,
        "FAIL gateway's egress to planted-api on http",
        ("bash",)),
    Gate(("deploy/helm/smoke.sh",), a_part_that_is_gone, "< commerce.planted.config", ("bash",)),
    Gate(
        ("deploy/helm/smoke.sh",),
        a_credential_nobody_presents,
        "FAIL gateway attaches no ClientCredentialsHandler in src/, so its descriptor declares none",
        ("bash",)),
)

# Apart, since each renders services by the dozen: the suite of each tool that renders. The rest of this one's is over
# made-up trees, or runs the gates above.
TOOL_GATES = tuple(
    Gate(
        ("-m", "unittest", "discover", "-s", f"tools/{tool}", "-p", f"test_{tool.replace('-', '_')}.py"),
        a_row_after_the_last,
        HOST_TABLE)
    for tool in ("new-service", "remove-service")
)

# The gateway reads its route file where it stands, so the planted one needs no second build.
BUILT_GATES = (
    Gate(
        (
            "test",
            "--test-modules",
            "artifacts/test-hosts/release/Gateway.Api.Tests",
            "--filter",
            "FullyQualifiedName~RouteConfigurationTests"),
        a_route_to_nothing,
        "planted",
        ("dotnet",)),
    # It reads what a restore recorded of each service.
    Gate((DECLARED,), a_service_nobody_wired, "holds no project, so nothing"),
    Gate(("build", BFF, "-c", "Release"), a_contract_nobody_serves, "planted.proto", ("dotnet",)),
    # In Debug, so the planted snapshot is in no binary a later step runs.
    Gate(
        (
            "test",
            "--project",
            "tests/Web.Bff.Tests",
            "-c",
            "Debug",
            "--filter",
            "FullyQualifiedName~ProjectionModelTests"),
        a_table_nobody_maps,
        "The_snapshot_holds_the_model_and_nothing_else",
        ("dotnet",)),
    Gate(
        (
            "test",
            "--test-modules",
            "artifacts/test-hosts/release/Platform.IntegrationTests",
            "--filter",
            "FullyQualifiedName~ContractShapeTests"),
        a_record_of_no_contract,
        "Common.Contracts.Planted.V1.PlantedHappened is gone",
        ("dotnet",)),
    Gate(
        (
            "test",
            "--test-modules",
            "artifacts/test-hosts/release/Web.Bff.Tests",
            "--filter",
            "FullyQualifiedName~RetentionMapTests"),
        a_window_nobody_keeps,
        "names RetentionPolicy.Planted",
        ("dotnet",)),
)

# The suites that log in to a real broker and a real Redis as an account §14.1's files declare.
ACCOUNT_SUITES = (
    "test",
    "--test-modules",
    "artifacts/test-hosts/release/Common.Infrastructure.Tests",
    "--filter",
    "FullyQualifiedName~RedisAclTests|FullyQualifiedName~SourceExchangeFilterBrokerTests")
# The composite host's world, which boots every host the Compose file names over the connections it gives them.
COMPOSITE_SUITE = (
    "test",
    "--test-modules",
    "artifacts/test-hosts/release/Platform.Composite.Tests",
    "--filter",
    "FullyQualifiedName~CompositeHostTests")
CONTAINER_GATES = (
    Gate(ACCOUNT_SUITES, a_user_granted_everything, "user planted-svc", ("dotnet",)),
    Gate(ACCOUNT_SUITES, a_grant_cut_too_far, "ACCESS_REFUSED", ("dotnet",)),
    Gate(COMPOSITE_SUITE, a_connection_to_nothing, "job is known for 'Planted'", ("dotnet",)),
)


def run(root: Path, gate: Gate) -> tuple[int, str]:
    # A checkout of CI's has no history, and the scaffold's suite fails there for want of it rather than skip.
    environment = {name: value for name, value in os.environ.items() if name != "CI"}
    done = subprocess.run(
        [*gate.program, *gate.command],
        cwd=root,
        env=environment,
        capture_output=True,
        text=True,
        encoding="utf-8")
    return done.returncode, done.stdout + done.stderr


def problems(root: Path, gates: tuple[Gate, ...] = GATES) -> list[str]:
    """What is wrong with each gate on this tree; a gate that is red already is not shown its mistake."""
    found: list[str] = []
    clean: dict[tuple[str, ...], tuple[int, str]] = {}
    for gate in gates:
        if not (root / gate.subject).exists():
            continue
        name = " ".join(gate.command)
        whole = (*gate.program, *gate.command)
        if whole not in clean:
            # Every mistake is taken out again, so a gate with two of them reads one clean tree.
            clean[whole] = run(root, gate)
            if (first := clean[whole])[0] != 0:
                found.append(f"{name} fails on the tree the removal left:\n{first[1]}")
        if clean[whole][0] != 0:
            continue
        with gate.plant(root):
            code, said = run(root, gate)
        if code == 0:
            found.append(f"{name} passes over the mistake planted for it, so its pass above says nothing")
        elif gate.refusal not in said:
            found.append(f"{name} fails on the planted mistake for another reason than {gate.refusal!r}:\n{said}")
    return found


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="gates_after.py", description="Run the gates a removal has to leave green.")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parents[2])
    apart = parser.add_mutually_exclusive_group()
    apart.add_argument("--charts", action="store_true", help="the smoke run of the charts, which needs Helm 3, alone")
    apart.add_argument("--built", action="store_true", help="the gates that need the built solution, and no other")
    apart.add_argument("--containers", action="store_true", help="those of them that start containers, and no other")
    apart.add_argument("--tools", action="store_true", help="the suites that render a service, and no other")
    args = parser.parse_args(argv)
    gates = (
        BUILT_GATES if args.built else CHART_GATES if args.charts else CONTAINER_GATES if args.containers
        else TOOL_GATES if args.tools else GATES)
    found = problems(args.repo_root, gates)
    for problem in found:
        print(f"gates_after.py: {problem}", file=sys.stderr)
    if not found:
        asked = sum((args.repo_root / gate.subject).exists() for gate in gates)
        print(f"{asked} gate(s) pass on what the removal left, and each refuses the mistake planted for it.")
    return 1 if found else 0


if __name__ == "__main__":
    raise SystemExit(main())
