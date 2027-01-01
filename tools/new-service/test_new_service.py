"""The scaffold's own tests, run against the real repository.

A fixture tree cannot drift from the template, so these render the real one;
`plan()` writes nothing. Run: cd tools/new-service && py -3.14 -m unittest
"""

import contextlib
import difflib
import importlib.util
import io
import os
import py_compile
import re
import shutil
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path, PurePosixPath
from unittest import mock

import new_service
import scaffold.composite
import scaffold.patch
import scaffold.render
import scaffold.reproduce
import scaffold.template
from new_service import (
    COPY_ROOTS,
    MIGRATIONS as MIGRATIONS_DIR,
    OMITTED,
    SCAN_ALLOW_LIST,
    SCAN_GATE,
    TEMPLATE_MIGRATIONS,
    Names,
    Plan,
    ScaffoldError,
    apply,
    environment_keys,
    load_scan_gate,
    main,
    plan,
)
from scaffold.template import FROZEN, SUFFIX, frozen, kept_as

REPO_ROOT = Path(__file__).resolve().parents[2]


def gate_module(name: str, filename: str):
    """A gate, imported from its own tree.

    Never a second copy of its selector here: the copy is the thing that stops
    agreeing with the gate, which is the failure the tests reading it are about.
    """
    path = REPO_ROOT / ".github" / name / filename
    spec = importlib.util.spec_from_file_location(filename.removesuffix(".py"), path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def comment_gate_module():
    """The comment gate, whose PATTERNS own which words count as history."""
    return gate_module("comment-gate", "comment_gate.py")


MIGRATION_ID = "20260809120000"
# The outbox migration's id, one minute on — the script derives it, and spelling
# it out here rather than calling next_migration_id keeps the assertion
# independent of the arithmetic it is checking.
OUTBOX_MIGRATION_ID = "20260809120100"
# And the inbox migration's, one minute on again, spelt out for the same reason.
INBOX_MIGRATION_ID = "20260809120200"
# And the retention index's, one minute on again.
RETENTION_MIGRATION_ID = "20260809120300"
# A port no Compose unit publishes: these tests render against the real
# repository, and the scaffold refuses a port that a file
# `deploy/compose/docker-compose.yml` includes already publishes.
PORT = 5199

# The second probe's port, below PORT because 5200 is published by
# deploy/compose/services/web-bff.yml. Named rather than written as arithmetic
# where it is used, where `PORT + 1` would read as a checked port and is a
# second allocation.
SECOND_PORT = PORT - 1


# Zulu and Yankee, names the platform will never take: a probe named after a
# real service makes every repository-backed render a refusal. Zulu also sorts
# after `Microsoft`, which the using-block test below needs to cover a service
# namespace sorting past EF's.
PROBE = "Zulu"
SECOND_PROBE = "Yankee"

# §14.1's model is an index plus one file per deployable unit, so a render
# CREATES the service's Compose file rather than splicing a block into a file
# every other service also owns. Spelt from the probe names, because the path
# is derived from the service name and an assertion that spelt it twice would
# stop agreeing with the script the moment either moved.
COMPOSE_INDEX = "deploy/compose/docker-compose.yml"
UNIT = f"deploy/compose/services/{PROBE.lower()}.yml"
SECOND_UNIT = f"deploy/compose/services/{SECOND_PROBE.lower()}.yml"
TEMPLATE_UNIT = "deploy/compose/services/catalog.yml"


def render(name: str = PROBE, port: int = PORT, repo_root: Path = REPO_ROOT) -> Plan:
    return plan(repo_root, name, port, MIGRATION_ID)


def template_copy(destination: Path) -> Path:
    """The template and the shared files a render edits, minus §15.1's gate.

    Only tests that break the template copy it; the secret scan is added by
    `template_copy_with_gate`, so the degraded path is tested both ways.
    """
    for root in (FROZEN,) if frozen(REPO_ROOT) else COPY_ROOTS:
        shutil.copytree(
            REPO_ROOT / root,
            destination / root,
            ignore=shutil.ignore_patterns("bin", "obj"),
        )
    for shared in (
        "Platform.slnx",
        "deploy/compose/docker-compose.yml",
        "deploy/compose/docker-compose.infra-only.yml",
        "deploy/compose/docker-compose.stress.yml",
        "deploy/compose/.env.example",
        "deploy/compose/rabbitmq/definitions.json",
        "deploy/compose/redis/users.conf",
    ):
        (destination / shared).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / shared, destination / shared)

    # Every file the index includes, read out of the index rather than listed
    # above. The port collision check reads them, and the index publishes
    # nothing itself, so a copy holding only the index would call every port
    # free. A fixed list would also name a file this fixture did not copy
    # once a scaffolded service's unit is committed.
    for _, entry in new_service.compose_included(REPO_ROOT):
        included = f"{new_service.COMPOSE_DIR}/{entry}"
        (destination / included).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / included, destination / included)

    return destination


def held(root: Path, relative: str) -> Path:
    """Where this copy has a template file, by the path it has in Catalog: there, or as Catalog's removal kept it."""
    return root / (kept_as(relative) if frozen(root) else relative)


def template_copy_with_gate(destination: Path) -> Path:
    """The same tree, and §15.1's secret scan beside it.

    The tree above has no `.github/`; this root is the positive control that
    makes the degraded step's absence of entries mean something.
    """
    root = template_copy(destination)
    shutil.copytree(
        REPO_ROOT / Path(SCAN_GATE).parent,
        root / Path(SCAN_GATE).parent,
        ignore=shutil.ignore_patterns("__pycache__"),
    )
    return root


def allow_list_entries(gate, text: str) -> tuple[list, list[str]]:
    """An allow-list body, parsed by the gate's own reader.

    What the entries mean is the gate's question; a second parser here would
    be a double agreeing with itself about a format neither owns.
    """
    with tempfile.TemporaryDirectory() as directory:
        # A `.txt`, because the gate reads one file or a directory of them and
        # this is the one-file form. The name is arbitrary; the `covers:` line
        # inside the body is what decides which entries the file may hold, and
        # it travels with the text the caller passed.
        path = Path(directory) / "one-tree.txt"
        path.write_bytes(text.encode("utf-8"))
        return gate.read_allowed(path, {rule.id for rule in gate.RULES})


def allow_list_files(root: Path) -> dict[str, str]:
    """Every allow-list file in a checkout, keyed by repository-relative path."""
    return {
        f"{SCAN_ALLOW_LIST}/{path.name}": path.read_bytes().decode("utf-8")
        for path in sorted((root / SCAN_ALLOW_LIST).glob("*.txt"))
    }


def allow_list_appended(rendered) -> dict[str, str]:
    """The allow-list files this render wrote, keyed the same way.

    A map and not a file: a service's Compose unit and its test fixtures are
    two trees, and a suite that read one would be blind to the other.
    """
    return {
        path: body
        for path, body in rendered.updated.items()
        if path.startswith(f"{SCAN_ALLOW_LIST}/")
    }



def coverage_filter() -> str:
    """§12.9's coverlet include filter, `[<assembly glob>]<type glob>`, as a regex over assembly names."""
    text = (REPO_ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    assembly = re.search(r"--coverlet-include \[([^\]]+)\]", text).group(1)
    return "^" + re.escape(assembly).replace(r"\*", ".*") + "$"

class RendersTheTemplate(unittest.TestCase):
    def setUp(self):
        self.rendered = render()

    def test_it_writes_nine_projects_five_service_three_test_and_test_support(self):
        for project in (
            "src/Services/Zulu/Zulu.Domain/Zulu.Domain.csproj",
            "src/Services/Zulu/Zulu.Application/Zulu.Application.csproj",
            "src/Services/Zulu/Zulu.Infrastructure/Zulu.Infrastructure.csproj",
            "src/Services/Zulu/Zulu.Migrator/Zulu.Migrator.csproj",
            "src/Services/Zulu/Zulu.Api/Zulu.Api.csproj",
            "tests/Zulu.Domain.Tests/Zulu.Domain.Tests.csproj",
            "tests/Zulu.Application.Tests/Zulu.Application.Tests.csproj",
            "tests/Zulu.Api.Tests/Zulu.Api.Tests.csproj",
            "tests/Zulu.TestSupport/Zulu.TestSupport.csproj",
        ):
            self.assertIn(project, self.rendered.created)

    def test_it_writes_both_dockerfiles(self):
        # §15.2 builds two images per service, and both need the -extra tag:
        # SqlClient refuses to open a connection under the globalization-
        # invariant mode plain chiselled runs in.
        for image in ("Zulu.Api", "Zulu.Migrator"):
            path = f"src/Services/Zulu/{image}/Dockerfile"
            self.assertIn(path, self.rendered.created)
            self.assertIn("-chiseled-extra", self.rendered.created[path])

    def test_it_writes_the_assembly_marker_the_gates_anchor_on(self):
        marker = "src/Services/Zulu/Zulu.Domain/AssemblyMarker.cs"
        self.assertIn(marker, self.rendered.created)
        self.assertIn("namespace Zulu.Domain;", self.rendered.created[marker])

    def test_no_generated_path_or_line_still_names_the_template(self):
        # The single best check a rename script can carry, and the one that
        # catches what the anchors cannot: a mention of Catalog or its slice in
        # a file nobody thought to patch. `plan` runs it too and refuses — this
        # asserts it is running, over every file, rather than trusting it.
        benign = re.compile(r"[Pp]roduction|ProductVersion")
        for path, text in self.rendered.created.items():
            self.assertNotRegex(path, r"(?i)catalog|roduct")
            self.assertNotRegex(benign.sub("", text), r"(?i)catalog|roduct", path)

    def test_it_renames_the_schema_the_keys_and_the_environment_variables(self):
        context = self.rendered.created[
            "src/Services/Zulu/Zulu.Infrastructure/Persistence/ZuluDbContext.cs"
        ]
        self.assertIn('const string schema = "zulu";', context)
        for table in ("OutboxMessage", "InboxMessage", "IdempotencyMarker"):
            self.assertIn(f"modelBuilder.ApplyConfiguration(new {table}Configuration(schema));", context)

        infrastructure = self.rendered.created[
            "src/Services/Zulu/Zulu.Infrastructure/DependencyInjection.cs"
        ]
        self.assertIn('configuration.GetConnectionString("Zulu")', infrastructure)

        migrator = self.rendered.created["src/Services/Zulu/Zulu.Migrator/MigratorHost.cs"]
        self.assertIn('GetConnectionString("ZuluMigrator")', migrator)

        self.assertIn("ZULU_MIGRATOR_CONNECTION", self.rendered.updated["deploy/compose/.env.example"])

    def test_the_messaging_registration_and_its_smoke_travel_with_the_template(self):
        # The bus wiring is template, not slice: a new service owns a bus
        # connection from its first commit, and the harness smoke proves the
        # pipeline with no broker running.
        messaging = self.rendered.created[
            "src/Services/Zulu/Zulu.Infrastructure/Messaging/DependencyInjection.cs"
        ]
        self.assertIn("public static IServiceCollection AddMassTransitMessaging(", messaging)
        self.assertIn('configuration.GetConnectionString("RabbitMq")', messaging)
        self.assertIn("namespace Zulu.Infrastructure.Messaging;", messaging)

        infrastructure = self.rendered.created[
            "src/Services/Zulu/Zulu.Infrastructure/DependencyInjection.cs"
        ]
        self.assertIn("services.AddMassTransitMessaging(configuration);", infrastructure)

        # ConfigureEndpoints(context) gives a registered consumer with no
        # explicit binding a queue named after its type, carrying neither the
        # inbox filter nor the retry policy §9.8 requires of every endpoint.
        # Catalog binds its consumer explicitly, so only a rendered service
        # shows the absence. The call, not the identifier, is asserted.
        self.assertNotIn("cfg.ConfigureEndpoints(", messaging)

        # A rendered service subscribes to nothing.
        self.assertNotIn(".AddConsumer<", messaging)
        self.assertNotIn(".ReceiveEndpoint(", messaging)
        self.assertNotIn("StockLevel", messaging)

        self.assertIn("tests/Zulu.Api.Tests/MessagingRegistrationTests.cs", self.rendered.created)


class CarriesTheWriteEndpointRule(unittest.TestCase):
    """ADR-058's gate travels to both host shapes, over a floor that says the host maps no write."""

    def suites(self):
        yield render().created[f"tests/{PROBE}.Api.Tests/WriteEndpointRuleTests.cs"]
        yield worker().created[f"tests/{PROBE}.Worker.Tests/WriteEndpointRuleTests.cs"]

    def test_the_rule_reads_the_rendered_service_s_own_commands(self):
        for suite in self.suites():
            self.assertIn(f".Offenders(Endpoints, typeof({PROBE}.Application.DependencyInjection).Assembly)", suite)

    def test_the_member_rule_reads_the_rendered_service_s_own_commands(self):
        # ADR-057's member rule travels unpatched: it is empty over a service
        # that declares no idempotent command, and reads its first one.
        for suite in self.suites():
            self.assertIn(
                "CommandFingerprintRule\n"
                f"            .Offenders(typeof({PROBE}.Application.DependencyInjection).Assembly)",
                suite.replace("\r\n", "\n"))

    def test_the_floor_is_inverted_and_still_looks_at_a_table(self):
        # A floor naming the template's writes would fail on a host that maps
        # none, and one deleted would leave the rule green over nothing.
        for suite in self.suites():
            self.assertIn("public void This_host_maps_no_write_for_the_rule_above_to_look_at_yet()", suite)
            self.assertIn("Names(WriteEndpointRule.Writes(Endpoints)).ShouldBeEmpty(", suite)
            self.assertIn(
                "Names(WriteEndpointRule.Unrestricted(Endpoints)).ShouldBe("
                '["Health checks", "Health checks", "Health checks"]);',
                suite)
            self.assertNotIn("gRPC", suite)


class CarriesTheChapterRules(unittest.TestCase):
    """§4.2's rules over a service's types travel to every shape, which declares what it holds none of."""

    HELD_BY_NONE = ["DomainEvents", "Repositories", "Entities", "QueryHandlers"]

    def suite(self, rendered, host):
        return rendered.created[f"tests/{PROBE}.{host}.Tests/ChapterRuleTests.cs"].replace("\r\n", "\n")

    def test_every_shape_runs_them_over_its_own_context_and_layers(self):
        application = f"typeof({PROBE}.Application.DependencyInjection).Assembly"
        shapes = (
            (render(), "Api", f"[typeof(AssemblyMarker).Assembly, {application}];"),
            (worker(), "Worker", f"[typeof(AssemblyMarker).Assembly, {application}];"),
            (pure_consumer(), "Worker", f"[{application}];"),
        )
        for rendered, host, layers in shapes:
            suite = self.suite(rendered, host)
            self.assertIn(f": ChapterRuleTests<{PROBE}DbContext>", suite)
            self.assertIn(f"Layers =>\n        {layers}", suite)

    def test_each_shape_declares_exactly_what_it_holds_none_of(self):
        # The outbox's lane is a stored enum, so only the shape with no outbox declares that it has none.
        for rendered, host, extra in (
            (render(), "Api", []),
            (worker(), "Worker", []),
            (pure_consumer(), "Worker", ["StoredEnums"]),
        ):
            declared = re.findall(r"RuleSubject\.(\w+)", self.suite(rendered, host))
            self.assertEqual(self.HELD_BY_NONE + extra, declared)


class OmitsTheSlice(unittest.TestCase):
    def setUp(self):
        self.rendered = render()

    def test_it_writes_nothing_from_the_catalog_slice(self):
        # Every omitted path, renamed, must be absent: a scaffolded service
        # carries the wiring, not the slice with the nouns changed.
        for omitted in OMITTED:
            if omitted in scaffold.render.STAND_INS:
                continue
            self.assertNotIn(omitted.replace("Catalog", "Zulu"), self.rendered.created)

    def test_a_stand_in_holds_its_own_text_and_none_of_the_template_file(self):
        # The one exemption above, held to exactly what it renders.
        for omitted, text in scaffold.render.STAND_INS.items():
            rendered = self.rendered.created[omitted.replace("Catalog", "Zulu")]
            self.assertEqual(text.replace("Catalog", "Zulu"), rendered.replace("\r\n", "\n"))

    def test_the_migrator_renders_the_seed_hook_and_no_seed_rows(self):
        # §14.3: the gate and the shared runner's registration travel; the template's rows do not.
        migrator = "src/Services/Zulu/Zulu.Migrator"
        host = self.rendered.created[f"{migrator}/MigratorHost.cs"]
        self.assertIn('bool.TryParse(builder.Configuration["Seed:Enabled"]', host)
        self.assertIn("if (requested && builder.Environment.IsDevelopment())", host)
        self.assertIn("MigratorCommand.AddRunner(builder.Services);", host)
        self.assertIn(
            "MigratorCommand.AddSeeder<ZuluSeeder>(builder.Services, (seeder, ct) => seeder.SeedAsync(ct));",
            host)
        command = self.rendered.created["src/Services/Zulu/Zulu.Infrastructure/Persistence/MigratorCommand.cs"]
        self.assertIn('services.AddMigrationRunner<ZuluDbContext>("Zulu", seeds: true);', command)
        # The runner is Common.Infrastructure's, so no copy of it is rendered to drift from the others.
        self.assertNotIn(f"{migrator}/MigrationRunner.cs", self.rendered.created)
        program = self.rendered.created[f"{migrator}/Program.cs"]
        self.assertIn("return await MigratorCommand.RunAsync(scope.ServiceProvider, CancellationToken.None);", program)
        seeder = self.rendered.created[f"{migrator}/ZuluSeeder.cs"]
        self.assertIn("public Task SeedAsync(CancellationToken ct)", seeder)
        self.assertNotIn("INSERT", seeder)
        self.assertNotIn("5eed", seeder)
        self.assertIn("tests/Zulu.Api.Tests/SeedGateTests.cs", self.rendered.created)

    def test_the_host_maps_no_endpoint_and_says_where_the_first_one_goes(self):
        program = self.rendered.created["src/Services/Zulu/Zulu.Api/Program.cs"]
        self.assertNotIn("MapProductEndpoints", program)
        self.assertIn("app.MapCommonHealthEndpoints();", program)
        self.assertIn("This service maps no endpoint of its own yet.", program)

    def test_the_validator_scan_re_anchors_on_the_assembly(self):
        # E.2.6's line still scans this assembly; it just cannot name a type
        # inside it, there being no validator yet and DependencyInjection
        # being static — CS0718, found by compiling the scaffolded service.
        application = self.rendered.created[
            "src/Services/Zulu/Zulu.Application/DependencyInjection.cs"
        ]
        self.assertIn("services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);", application)

    def test_the_repository_registration_is_gone_and_the_unit_of_work_is_not(self):
        infrastructure = self.rendered.created[
            "src/Services/Zulu/Zulu.Infrastructure/DependencyInjection.cs"
        ]
        self.assertIn("services.AddScoped<IUnitOfWork, EfUnitOfWork>();", infrastructure)
        self.assertNotIn("IRepository", infrastructure)

    def test_both_architecture_gates_anchor_on_the_marker(self):
        domain = self.rendered.created["tests/Zulu.Domain.Tests/ArchitectureTests.cs"]
        self.assertIn("typeof(AssemblyMarker).Assembly", domain)
        self.assertIn('string[] allowed = ["Common.Domain", "System.Runtime"];', domain)

        application = self.rendered.created["tests/Zulu.Application.Tests/ArchitectureTests.cs"]
        self.assertIn("typeof(AssemblyMarker).Assembly", application)
        self.assertIn("using Zulu.Domain;", application)

    def test_the_application_test_project_carries_no_container_wiring(self):
        # With no handler test there is no collection member and no fixture
        # consumer, so the references and the provider package go with them.
        csproj = self.rendered.created[
            "tests/Zulu.Application.Tests/Zulu.Application.Tests.csproj"
        ]
        self.assertNotIn("Zulu.TestSupport.csproj", csproj)
        self.assertNotIn("Zulu.Infrastructure.csproj", csproj)
        self.assertNotIn("Microsoft.EntityFrameworkCore.SqlServer", csproj)
        self.assertNotIn("tests/Zulu.Application.Tests/IntegrationCollection.cs", self.rendered.created)

    def test_the_application_project_carries_no_dapper_until_its_first_query(self):
        csproj = self.rendered.created[
            "src/Services/Zulu/Zulu.Application/Zulu.Application.csproj"
        ]
        self.assertNotIn('PackageReference Include="Dapper"', csproj)
        self.assertIn('PackageReference Include="FluentValidation"', csproj)

    def test_the_infrastructure_references_dapper_only_if_it_uses_it(self):
        # Both sides: Common.Infrastructure carries Dapper transitively, so a rendered build would miss a user.
        prefix = "src/Services/Zulu/Zulu.Infrastructure/"
        self.assertNotIn(
            'PackageReference Include="Dapper"',
            self.rendered.created[f"{prefix}Zulu.Infrastructure.csproj"])
        users = [p for p, t in self.rendered.created.items() if p.startswith(prefix) and "using Dapper;" in t]
        self.assertEqual([], users)

    def test_the_api_suite_carries_no_nsubstitute_once_its_one_user_is_dropped(self):
        self.assertNotIn("tests/Zulu.Api.Tests/OutboxTransportIdentityTests.cs", self.rendered.created)
        csproj = self.rendered.created["tests/Zulu.Api.Tests/Zulu.Api.Tests.csproj"]
        self.assertNotIn('PackageReference Include="NSubstitute"', csproj)
        self.assertIn('PackageReference Include="MassTransit"', csproj)

    def test_the_registration_suite_keeps_the_tests_about_the_template(self):
        # The exact set, in declaration order, which is the order the
        # registrations run in. `assertIn`s could not fail if the dispatcher
        # test were dropped, the one registration whose absence makes the
        # first resolved TransactionBehavior throw, and a set comparison would
        # pass a suite that lost the pipeline ordering test.
        tests = self.rendered.created["tests/Zulu.Application.Tests/DependencyInjectionTests.cs"]

        self.assertEqual(
            [
                "AddZuluApplication_registers_the_dispatcher_scoped",
                "AddZuluApplication_registers_the_system_clock",
                "AddZuluApplication_registers_the_request_metrics_singleton",
                "AddZuluApplication_registers_the_real_domain_event_dispatcher_scoped",
                "AddZuluApplication_registers_the_projection_registry_scoped",
                "AddZuluApplication_registers_the_allow_list_mapper",
                "AddZuluApplication_registers_the_four_behaviours_in_pipeline_order",
                "AddZuluApplication_registers_the_key_carrier_the_two_behaviours_share",
            ],
            re.findall(r"public void (\w+)\(\)", tests),
        )


class GeneratedGuidanceIsTrue(unittest.TestCase):
    """A generated comment must be true of the service it lands in.

    The rename turns "as Catalog does" into a sentence about the wrong service,
    which the straggler check cannot catch, so these render under a second probe.
    """

    def setUp(self):
        # SECOND_PORT rather than a literal a later service could publish.
        self.rendered = render(name=SECOND_PROBE, port=SECOND_PORT)

    def claim(self, path: str) -> str:
        # Normalised, because these assertions are about wording and a
        # multi-line phrase spelt with LF would otherwise pass on the runner
        # and fail here — the same trap the anchors themselves fell into.
        return self.rendered.created[path].replace("\r\n", "\n")

    def test_the_host_does_not_cite_itself_as_the_precedent(self):
        program = self.claim("src/Services/Yankee/Yankee.Api/Program.cs")
        self.assertNotIn("as Yankee does", program)

        # What replaced the unauthenticated note has to keep saying where the
        # first endpoint goes and what shape it takes.
        self.assertIn("This service maps no endpoint of its own yet", program)
        self.assertIn("behind RequireAuthorization at the group (§11.4)", program)
        self.assertIn("This service registers no permission policy", program)

    def test_the_host_keeps_the_middleware_but_not_the_policies(self):
        # A policy belongs to the endpoint that names it and leaves with the
        # slice, while token validation belongs to every host (§11.2) and stays.
        program = self.claim("src/Services/Yankee/Yankee.Api/Program.cs")

        self.assertIn("app.UseAuthentication();", program)
        self.assertIn("app.UseAuthorization();", program)
        self.assertNotIn("\n    .AddAuthorizationBuilder()", program)
        self.assertNotIn("AddPolicy(YankeePermissions", program)

    def test_the_registration_suite_does_not_send_the_reader_to_itself(self):
        tests = self.claim("tests/Yankee.Application.Tests/DependencyInjectionTests.cs")
        self.assertNotIn("Yankee.Application.Tests carries both", tests)

    def test_the_two_missing_tests_are_conditioned_separately(self):
        # "write them with the first command and query" conflated two
        # independent triggers: a query-only slice was told to wait for a
        # command and to add a validator test with no validator to scan for.
        tests = self.claim("tests/Yankee.Application.Tests/DependencyInjectionTests.cs")
        self.assertIn("each bring back their own registration test", tests)
        self.assertIn("first handler of either kind", tests)
        self.assertIn("first validator", tests)
        self.assertNotIn("with the first command and query", tests)

    def test_the_validator_note_does_not_cite_a_suite_without_the_test(self):
        di = self.claim("src/Services/Yankee/Yankee.Application/DependencyInjection.cs")
        self.assertNotIn("Yankee.Application.Tests carries", di)

    def test_the_domain_gate_does_not_claim_a_history_the_service_lacks(self):
        gate = self.claim("tests/Yankee.Domain.Tests/ArchitectureTests.cs")
        self.assertNotIn("the ones Yankee added", gate)

    def test_the_endpoints_gate_says_what_it_is_looking_at(self):
        # The template's own line is true of any host, so it travels unpatched.
        gate = self.claim("tests/Yankee.Api.Tests/ArchitectureTests.cs")
        self.assertNotIn("forbidden reference in Yankee before being trusted", gate)
        self.assertIn("Program's presence says the rule is looking at this host", gate)

    def test_no_generated_file_carries_a_history_this_service_has_not_got(self):
        """A service rendered today has no past, so nothing in it may narrate one.

        The template is Catalog itself, so history reaches every later service.
        The gate's patterns are imported, bar emphasis; whole files are read.
        """
        gate = comment_gate_module()
        exempt = "emphasis"
        patterns = [(name, pattern) for name, pattern, _ in gate.PATTERNS if name != exempt]
        self.assertEqual(
            len(gate.PATTERNS) - 1,
            len(patterns),
            f"the comment gate no longer names exactly one {exempt!r} pattern")

        for path, text in self.rendered.created.items():
            body = text.replace("\r\n", "\n")
            for name, pattern in patterns:
                match = pattern.search(body)
                if match is None:
                    continue
                self.fail(
                    f"{path} names {name} ({match.group(0)!r}) — a service rendered today "
                    f"inherits it as its own history:\n"
                    f"{body[max(0, match.start() - 170) : match.end() + 170]}")

    def test_the_fixture_does_not_claim_a_consumer_that_does_not_reference_it(self):
        # The scaffold drops the application suite's TestSupport reference —
        # there is no handler test to need it — so a fixture claiming to serve
        # both suites is describing the template, not this service.
        fixture = self.claim("tests/Yankee.TestSupport/ServiceFixture.cs")
        self.assertNotIn("serves <c>Yankee.Application.Tests</c> and", fixture)

        csproj = self.claim("tests/Yankee.Api.Tests/Yankee.Api.Tests.csproj")
        self.assertNotIn("shared with\n         Yankee.Application.Tests", csproj)

    def test_the_fixture_names_no_peer_and_no_contract(self):
        # A rendered fixture names no peer service and no peer contract, so
        # the doc comment stays true of a service that consumes nothing of
        # Inventory's.
        fixture = self.claim("tests/Yankee.TestSupport/ServiceFixture.cs")
        self.assertNotIn("StockLevel", fixture)
        self.assertNotIn("Inventory", fixture)

        # A rendered service starts with no consumer and no receive endpoint,
        # so it has no reason to inherit the harness's wider write a consuming
        # service's fixture overrides; that override belongs with a service's
        # first consumer.
        self.assertIn("ServiceFixture<", fixture)
        self.assertNotIn("HarnessWrite", fixture)


# The comment share, in per cent, that a rendered service's C# may reach.
COMMENT_CEILING = 20


def template_of(path: str, names: Names) -> str | None:
    """The renamed template text a created path was copied from, or None where it has no counterpart."""
    relative = path
    for mine, template in (
        (f"{names.pascal}.{names.host}", f"{new_service.TEMPLATE}.{new_service.API_HOST}"),
        (f"{names.pascal}{names.host}", f"{new_service.TEMPLATE}{new_service.API_HOST}"),
        (names.pascal, new_service.TEMPLATE),
        (names.lower, new_service.TEMPLATE.lower()),
    ):
        relative = relative.replace(mine, template)
    source = REPO_ROOT / relative
    if relative.startswith(f"{MIGRATIONS_DIR}/") and (stamp := re.fullmatch(r"\d{14}_(.+)", source.name)):
        source = next(source.parent.glob(f"*_{stamp.group(1)}"), None)
    if source is None or not source.is_file():
        return None
    return names.rename(source.read_bytes().decode("utf-8-sig")).replace("\r\n", "\n")


def changed_lines(before: str, after: str) -> set[int]:
    """The line numbers of `after` that a line diff from `before` adds or replaces."""
    matcher = difflib.SequenceMatcher(None, before.split("\n"), after.split("\n"), autojunk=False)
    return {
        number + 1
        for tag, _, _, start, stop in matcher.get_opcodes()
        if tag in ("replace", "insert")
        for number in range(start, stop)
    }


def budget_breaches(rendered: Plan, names: Names) -> list[str]:
    """The comment gate's findings in the lines a render writes, and its C# share against COMMENT_CEILING."""
    gate = comment_gate_module()
    breaches: list[str] = []
    comment = code = 0
    for path, text in sorted({**rendered.created, **rendered.updated}.items()):
        if gate.reader_for(path) is None:
            continue
        body = text.lstrip("\ufeff").replace("\r\n", "\n")
        lines = gate.scan(path, body)
        every = {line.number for line in lines}
        if path in rendered.updated:
            before = (REPO_ROOT / path).read_bytes().decode("utf-8-sig").replace("\r\n", "\n")
        else:
            before = template_of(path, names)
        written = every if before is None else changed_lines(before, body)
        breaches += [f"{path}:{line}: {message}" for _, line, message in gate.findings(path, lines, written)]
        if path in rendered.created and path.endswith(".cs"):
            counted = gate.tally(lines, every)
            comment, code = comment + counted[0], code + counted[1]
    if not code:
        breaches.append("the render holds no C# for the ceiling to weigh")
    elif (share := comment * 100 / (comment + code)) > COMMENT_CEILING:
        breaches.append(f"the rendered C# is {share:.1f}% comment, over COMMENT_CEILING's {COMMENT_CEILING}%")
    return breaches


class RendersInsideTheCommentBudget(unittest.TestCase):
    """The comment gate's findings over what a render writes, and the C# share against COMMENT_CEILING."""

    PROGRAM = "src/Services/Catalog/Catalog.Api/Program.cs"

    def test_an_api_render(self):
        breaches = budget_breaches(render(), Names(PROBE))
        self.assertEqual([], breaches, "\n".join(breaches))

    def test_a_worker_render(self):
        breaches = budget_breaches(worker(), Names(PROBE, new_service.WORKER_HOST))
        self.assertEqual([], breaches, "\n".join(breaches))

    def test_a_pure_consumer_render(self):
        breaches = budget_breaches(pure_consumer(), Names(PROBE, new_service.WORKER_HOST, True))
        self.assertEqual([], breaches, "\n".join(breaches))

    def test_the_compose_unit_a_render_creates_is_inside_the_budget_whole(self):
        # Created rather than spliced, so the pull request that adds it is every
        # line of it: the gate judges the template's blocks in the copy too.
        gate = comment_gate_module()
        for rendered in (render(), worker(), pure_consumer()):
            unit = rendered.created[UNIT].replace("\r\n", "\n")
            lines = gate.scan(UNIT, unit)
            every = {line.number for line in lines}
            self.assertEqual([], [message for _, _, message in gate.findings(UNIT, lines, every)])

    def test_a_template_that_argues_is_refused(self):
        run = "        return app;\n"

        def program(replacement: str):
            patches = (*scaffold.patch.PATCHES[self.PROGRAM], (run, replacement + run))
            return mock.patch.dict(scaffold.patch.PATCHES, {self.PROGRAM: patches})

        remarks = "/// <remarks>Kept until it is not.</remarks>\npublic sealed class"
        cases = (
            (program("        // Why.\n" * 6), "/Program.cs:", ": a comment block runs 6 lines, over 5"),
            (
                mock.patch.object(
                    scaffold.render,
                    "ASSEMBLY_MARKER",
                    scaffold.render.ASSEMBLY_MARKER.replace("public sealed class", remarks)),
                "/AssemblyMarker.cs:",
                ": a <remarks> cites no section, ADR or cref"),
            (
                program("        // §11.4.\n\n" * 800),
                "the rendered C# is ",
                f"% comment, over COMMENT_CEILING's {COMMENT_CEILING}%"),
        )
        for mutation, where, message in cases:
            with self.subTest(message), mutation:
                breaches = budget_breaches(render(), Names(PROBE))
                self.assertTrue(any(where in breach and message in breach for breach in breaches), breaches)


class TheMigrationAndItsSnapshot(unittest.TestCase):
    def setUp(self):
        self.rendered = render()
        self.prefix = "src/Services/Zulu/Zulu.Infrastructure/Persistence/Migrations"

    def test_it_copies_initial_create_under_a_fresh_id(self):
        migration = f"{self.prefix}/{MIGRATION_ID}_InitialCreate.cs"
        self.assertIn(migration, self.rendered.created)
        self.assertIn('migrationBuilder.EnsureSchema("zulu")', self.rendered.created[migration])

    def test_the_file_name_and_the_migration_attribute_agree(self):
        # EF resolves the id from the attribute and the zulu from the file
        # name; a pair that disagreed would apply under one identity and be
        # recorded under another.
        designer = self.rendered.created[f"{self.prefix}/{MIGRATION_ID}_InitialCreate.Designer.cs"]
        self.assertIn(f'[Migration("{MIGRATION_ID}_InitialCreate")]', designer)

    def test_it_copies_the_outbox_migration_under_the_next_id(self):
        # §9.4's table is wiring every service has, so it travels with
        # InitialCreate rather than being dropped with Catalog's model changes.
        # A scaffolded service without it would carry the dispatcher and log a
        # failed claim twice a second from its first boot.
        migration = f"{self.prefix}/{OUTBOX_MIGRATION_ID}_AddOutbox.cs"
        self.assertIn(migration, self.rendered.created)
        self.assertIn('name: "OutboxMessages"', self.rendered.created[migration])

    def test_the_outbox_migration_is_ordered_after_the_schema(self):
        # EF applies in id order, and the outbox table cannot be created in a
        # schema that does not exist yet.
        self.assertLess(MIGRATION_ID, OUTBOX_MIGRATION_ID)

    def test_it_copies_the_inbox_migration_under_the_id_after_that(self):
        # §9.5's table travels for the mirror of the outbox's reason: the
        # retention purge deletes from every table it was given from first
        # boot, so a service carrying the purge without this table logs a
        # failed delete every pass. Consuming nothing does not exempt it —
        # the template itself consumes nothing and has the table for this.
        migration = f"{self.prefix}/{INBOX_MIGRATION_ID}_AddInbox.cs"
        self.assertIn(migration, self.rendered.created)
        self.assertIn('name: "InboxMessages"', self.rendered.created[migration])
        self.assertLess(OUTBOX_MIGRATION_ID, INBOX_MIGRATION_ID)

    def test_it_copies_the_retention_index_under_the_id_after_that(self):
        # The purge's index travels for the same reason the tables do, and its
        # absence is the quietest of the three: the claim's index is filtered
        # `WHERE ProcessedAt IS NULL`, so it excludes every row the purge
        # deletes and the hourly pass scans the whole outbox table.
        migration = f"{self.prefix}/{RETENTION_MIGRATION_ID}_AddOutboxRetentionIndex.cs"
        self.assertIn(migration, self.rendered.created)
        self.assertIn('name: "IX_Outbox_Processed"', self.rendered.created[migration])
        self.assertIn('filter: "[ProcessedAt] IS NOT NULL"', self.rendered.created[migration])
        self.assertLess(INBOX_MIGRATION_ID, RETENTION_MIGRATION_ID)

    def test_the_snapshot_comes_from_the_last_migrations_designer(self):
        # The snapshot describes the model the service ends up with, so it is
        # derived from whichever template migration applies last. An earlier
        # designer has no symptom until the service's first `migrations add`,
        # where EF would emit a CreateTable for a table already created.
        snapshot = self.rendered.created[f"{self.prefix}/ZuluDbContextModelSnapshot.cs"]
        self.assertNotIn("[Migration(", snapshot)
        self.assertNotIn("partial class AddOutboxRetentionIndex", snapshot)
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Inbox.InboxMessage"', snapshot)
        self.assertIn('.HasDatabaseName("IX_Outbox_Processed")', snapshot)
        # DropInboxHandledAtIndex drops it, so a designer before that one still holds the index (ADR-186).
        self.assertNotIn("IX_Inbox_HandledAt", snapshot)
        # IncludeProcessedAtInClaimIndex is the last, so an earlier designer leaves the column out (ADR-195).
        self.assertIn('new[] { "Lane", "Attempts", "LockedUntil", "ProcessedAt" }', snapshot)

    def test_the_inbox_migration_keeps_no_claim_about_the_templates_own_row(self):
        # The template carries this table while binding no receive endpoint,
        # and *why* is a fact about its row in §3.2 rather than about the
        # service being scaffolded. The rule survives the copy; the reason does
        # not travel with it.
        migration = self.rendered.created[f"{self.prefix}/{INBOX_MIGRATION_ID}_AddInbox.cs"]
        self.assertIn("runs from first boot and deletes from every", migration)
        self.assertNotIn("Consumes cell", migration)

    def test_it_leaves_no_later_catalog_migration_behind(self):
        # Every template migration, its designer, and one snapshot — derived
        # from TEMPLATE_MIGRATIONS rather than written out, because a literal
        # here is a second place to edit when that tuple grows and it says
        # nothing the tuple does not. Catalog's own AddProducts is what must
        # not be here.
        migrations = [path for path in self.rendered.created if path.startswith(self.prefix)]
        self.assertEqual((len(TEMPLATE_MIGRATIONS) * 2) + 1, len(migrations), migrations)
        self.assertFalse([path for path in migrations if "AddProducts" in path])

    def test_the_snapshot_describes_the_technical_tables_and_nothing_else(self):
        # Catalog's snapshot cannot be copied: it describes Product, and the next
        # `migrations add` here would generate a drop for a table that never
        # existed. This one describes the model a scaffolded service has: the
        # outbox, the inbox and §8.5's marker, no aggregate. The inbox is the
        # half easy to miss; omitting it emits a second CreateTable.
        snapshot = self.rendered.created[f"{self.prefix}/ZuluDbContextModelSnapshot.cs"]
        self.assertIn("partial class ZuluDbContextModelSnapshot : ModelSnapshot", snapshot)
        self.assertIn("protected override void BuildModel(ModelBuilder modelBuilder)", snapshot)
        self.assertIn('.HasDefaultSchema("zulu")', snapshot)
        self.assertNotIn("[Migration(", snapshot)
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Outbox.OutboxMessage"', snapshot)
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Inbox.InboxMessage"', snapshot)
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Idempotency.IdempotencyMarker"', snapshot)
        self.assertEqual(3, snapshot.count("modelBuilder.Entity("))
        self.assertNotIn("Product", snapshot.replace("ProductVersion", ""))

    def test_the_machine_owned_files_keep_the_sorted_using_block_ef_writes(self):
        # The rename moves the service's namespace past Microsoft's in the sort
        # order, and EF writes that block sorted. The order is spelt out, not
        # re-derived, so the assertion is independent of the script's sort: it
        # is what `dotnet ef migrations add` produced, System first.
        # System.Collections.Generic is absent: the aggregate is removed (§5.3).
        system = ["using System;"]
        efcore = [
            "using Microsoft.EntityFrameworkCore;",
            "using Microsoft.EntityFrameworkCore.Infrastructure;",
            "using Microsoft.EntityFrameworkCore.Metadata;",
        ]
        tail = ["using Microsoft.EntityFrameworkCore.Storage.ValueConversion;"]
        expected = {
            f"{self.prefix}/{MIGRATION_ID}_InitialCreate.Designer.cs": [
                *efcore,
                "using Microsoft.EntityFrameworkCore.Migrations;",
                *tail,
                "using Zulu.Infrastructure.Persistence;",
            ],
            f"{self.prefix}/{OUTBOX_MIGRATION_ID}_AddOutbox.Designer.cs": [
                *system,
                *efcore,
                "using Microsoft.EntityFrameworkCore.Migrations;",
                *tail,
                "using Zulu.Infrastructure.Persistence;",
            ],
            f"{self.prefix}/ZuluDbContextModelSnapshot.cs": [
                *system,
                *efcore,
                *tail,
                "using Zulu.Infrastructure.Persistence;",
            ],
        }
        for machine_owned, usings in expected.items():
            text = self.rendered.created[machine_owned]
            self.assertEqual(usings, [line for line in text.splitlines() if line.startswith("using ")])

    def test_the_machine_owned_files_keep_their_byte_order_mark(self):
        for machine_owned in (
            f"{self.prefix}/{MIGRATION_ID}_InitialCreate.Designer.cs",
            f"{self.prefix}/ZuluDbContextModelSnapshot.cs",
        ):
            text = self.rendered.created[machine_owned]
            self.assertTrue(text.startswith("\ufeff"), machine_owned)


class EditsTheSharedFiles(unittest.TestCase):
    def setUp(self):
        self.rendered = render()

    def test_the_solution_gains_a_folder_of_five_and_four_test_entries(self):
        solution = self.rendered.updated["Platform.slnx"]
        self.assertIn('<Folder Name="/src/Services/Zulu/">', solution)
        for layer in ("Api", "Application", "Domain", "Infrastructure", "Migrator"):
            self.assertIn(
                f'<Project Path="src/Services/Zulu/Zulu.{layer}'
                f'/Zulu.{layer}.csproj" />',
                solution,
            )
        for suite in ("Api.Tests", "Application.Tests", "Domain.Tests", "TestSupport"):
            self.assertIn(f'<Project Path="tests/Zulu.{suite}/Zulu.{suite}.csproj" />', solution)

    def test_the_solution_stays_sorted(self):
        solution = self.rendered.updated["Platform.slnx"]
        tests = re.findall(r'<Project Path="tests/([^"]+)" />', solution)
        self.assertEqual(sorted(tests), tests)
        services = re.findall(r'<Folder Name="/src/Services/([^/]+)/">', solution)
        self.assertEqual(sorted(services), services)

    def test_the_unit_is_created_included_last_and_published_on_the_requested_port(self):
        index = self.rendered.updated[COMPOSE_INDEX].replace("\r\n", "\n").split("\n")
        self.assertIn("  - services/zulu.yml", index)
        self.assertGreater(
            index.index("  - services/zulu.yml"),
            index.index("  - services/web-bff.yml"),
            "a unit joins after the ones already there, so services accumulate in order",
        )

        unit = self.rendered.created[UNIT]
        self.assertIn("  zulu-migrator:", unit)
        self.assertIn("  zulu-api:", unit)
        self.assertIn(f'ports: [ "127.0.0.1:{PORT}:8080" ]', unit)

    def test_the_template_s_own_unit_is_not_touched(self):
        # The only Compose file a render writes to is the index, and the only
        # one it creates is its own, so the template's unit is untouched.
        self.assertNotIn(TEMPLATE_UNIT, self.rendered.updated)
        self.assertNotIn(TEMPLATE_UNIT, self.rendered.created)
        compose_written = [
            path
            for path in {**self.rendered.created, **self.rendered.updated}
            if path.startswith("deploy/compose/") and path.endswith(".yml")
        ]
        self.assertEqual(
            sorted([
                COMPOSE_INDEX,
                "deploy/compose/docker-compose.infra-only.yml",
                "deploy/compose/docker-compose.stress.yml",
                scaffold.composite.COMPOSITE_COMPOSE,
                UNIT,
            ]),
            sorted(compose_written),
        )

    def test_every_mapping_in_the_rendered_file_is_bound_to_loopback(self):
        # §14.1 publishes on 127.0.0.1 because the credentials in that file are
        # development defaults, so the interface is the control in front of
        # them. Every other assertion here passes on a 0.0.0.0 bind, so the
        # subject is the mapping's shape, in every mapping of the rendered
        # unit. `RefusesToRun` covers the rule from the template's side.
        unit = self.rendered.created[UNIT]
        mappings = [
            mapping
            for published in re.findall(r"ports: \[ ([^\]]*)\]", unit)
            for mapping in re.findall(r'"([^"]+)"', published)
        ]
        # The positive control: a pattern that matched nothing would pass the
        # loop below in silence, which is this repository's most-repeated way
        # for a check to stop checking.
        self.assertGreaterEqual(len(mappings), 1, "found no published mapping to judge")
        for mapping in mappings:
            self.assertTrue(
                mapping.startswith("127.0.0.1:"),
                f"{mapping} publishes on every interface",
            )

    def test_the_host_probes_itself_and_waits_on_no_seed_consumer(self):
        # §14.1's healthcheck runs the rendered host's own dll, and §14.3's
        # start order is the template's seed and not the rendered service's.
        unit = self.rendered.created[UNIT].replace("\r\n", "\n")
        self.assertIn('test: [ "CMD", "dotnet", "Zulu.Api.dll", "--probe" ]', unit)
        self.assertNotIn("ordering-api:", unit)
        self.assertNotIn("web-bff:", unit)
        # A removal of Ordering takes its line of the order, so the BFF's is the one every template has.
        template, _ = scaffold.template.read_template(REPO_ROOT, TEMPLATE_UNIT)
        self.assertIn(scaffold.render.TEMPLATE_START_ORDER.splitlines()[-1], template)
        program = self.rendered.created["src/Services/Zulu/Zulu.Api/Program.cs"]
        self.assertIn("Environment.Exit(await HealthProbe.RunAsync());", program)

    def test_the_compose_pair_keeps_the_two_key_split_of_section_7_1(self):
        unit = self.rendered.created[UNIT]
        self.assertIn("ConnectionStrings__ZuluMigrator:", unit)
        self.assertIn("ConnectionStrings__Zulu:", unit)
        self.assertIn("condition: service_completed_successfully", unit)

    def test_the_api_block_carries_the_bus_key_and_waits_for_the_broker(self):
        # The bus wiring is template, not slice: AddMassTransitMessaging
        # throws without the key, so an api block missing it cannot start.
        # The migrator half must not gain either line, as a job host has no
        # bus. The api block runs to the end of the file, as the unit holds
        # the pair and nothing after it.
        unit = self.rendered.created[UNIT].replace("\r\n", "\n")
        api = unit[unit.index("  zulu-api:"):]
        # The service's own broker account, not `guest`. The rename carries both
        # halves, the login and the password, so a scaffolded service arrives
        # with an identity of its own.
        self.assertIn('ConnectionStrings__RabbitMq: "amqp://zulu-svc:local-dev-zulu@rabbitmq:5672"', api)
        self.assertNotIn("guest:guest", api)
        self.assertIn("rabbitmq: { condition: service_healthy }", api)

        migrator = unit[unit.index("  zulu-migrator:"): unit.index("  zulu-api:")]
        self.assertNotIn("RabbitMq", migrator)

    def test_the_service_gets_a_broker_account_it_can_actually_authenticate_with(self):
        # The broker has no shared account, so a service the scaffold renders
        # and nobody grants fails authentication and reports nothing a reader
        # would connect to a missing definitions entry. The compose block above
        # names `zulu-svc`; this is the other half of that name existing.
        import base64
        import hashlib
        import json

        definitions = json.loads(
            self.rendered.updated["deploy/compose/rabbitmq/definitions.json"])

        account = next((user for user in definitions["users"] if user["name"] == "zulu-svc"), None)
        self.assertIsNotNone(account, "no zulu-svc user in definitions.json")
        self.assertEqual([], account["tags"], "a service account needs no tags")

        # THE HASH IS COMPUTED, NOT COPIED. RabbitMQ stores
        # base64(salt || sha256(salt || utf8(password))), so an entry that
        # copied Catalog's hash would authenticate Catalog's password under
        # Zulu's name — one credential, two services, and the compose block
        # says `local-dev-zulu` while the broker expects `local-dev-catalog`.
        raw = base64.b64decode(account["password_hash"])
        salt, stored = raw[:4], raw[4:]
        self.assertEqual(
            hashlib.sha256(salt + b"local-dev-zulu").digest(),
            stored,
            "the hash does not verify against the password the compose block carries")

        permission = next((entry for entry in definitions["permissions"] if entry["user"] == "zulu-svc"), None)
        self.assertIsNotNone(permission, "no zulu-svc permissions in definitions.json")

        # Its own contracts, and nobody else's. The template is a publisher, so
        # it inherits a publisher's grant; the negative half is what
        # check_permissions.py holds every service to.
        self.assertIn("Zulu", permission["write"])
        self.assertNotIn("Catalog", permission["write"])
        self.assertNotIn("ordering-", permission["write"])

        # And it binds no context the render does not subscribe it to: the
        # template's Inventory consumer is omitted, so its grant goes with it.
        self.assertEqual("^(zulu-|Common\\.Contracts(\\.Zulu\\.V1:|:)|MassTransit:)", permission["configure"])
        self.assertEqual(
            "^(zulu-|Common\\.Contracts\\.Zulu\\.V1:|MassTransit:(ReceiveFault$|Fault--("
            "Zulu\\.Infrastructure\\.Messaging:)))",
            permission["read"])

    def test_the_service_gets_the_redis_user_its_unit_names(self):
        # §8.1's per-service ACL user: the unit's connection strings name it,
        # and an instance with no such user refuses every command it sends.
        unit = self.rendered.created[UNIT].replace("\r\n", "\n")
        self.assertIn('"redis-cache:6379,user=zulu-svc,password=local-dev-zulu"', unit)
        self.assertIn('"redis-coordination:6379,user=zulu-svc,password=local-dev-zulu"', unit)

        users = self.rendered.updated["deploy/compose/redis/users.conf"].replace("\r\n", "\n")
        mine = [line for line in users.split("\n") if line.startswith("user zulu-svc ")]
        self.assertEqual(1, len(mine), "no single zulu-svc user in users.conf")
        self.assertIn(" >local-dev-zulu ", mine[0])
        # The key pattern is the host's ApplicationName, which RedisKeys prefixes (§8.3).
        self.assertIn(" ~Zulu.Api:* ", mine[0])
        self.assertNotIn("Catalog", mine[0])
        before = (REPO_ROOT / "deploy/compose/redis/users.conf").read_text(encoding="utf-8").split("\n")
        self.assertEqual(
            [line for line in before if line],
            [line for line in users.split("\n") if line and line not in mine])

    def test_both_halves_of_the_pair_join_the_excluded_profile(self):
        # §14.1's own rule: every unit the index includes joins this list in
        # the same change, or `up` on the override starts a service the
        # developer is running on the host. The override is the one Compose
        # file the split leaves shared — it merges over a resolved model, so
        # it cannot be divided per service the way the model itself is.
        override = self.rendered.updated["deploy/compose/docker-compose.infra-only.yml"]
        lines = override.replace("\r\n", "\n")
        self.assertIn('  zulu-migrator:\n    profiles: [ "excluded" ]', lines)
        self.assertIn('  zulu-api:\n    profiles: [ "excluded" ]', lines)

    def test_the_rendered_host_is_sampled_by_the_stress_override(self):
        # ADR-160: Common.Web's suite holds every exporting host to this merge, so a render
        # without it fails there.
        override = self.rendered.updated["deploy/compose/docker-compose.stress.yml"]
        self.assertIn("  zulu-api:\n    environment:\n      <<: *trace-sampling\n\n", override.replace("\r\n", "\n"))

    def test_no_building_block_is_written(self):
        # ADR-062: an adopter keeps the building blocks, and the host's meter prefix
        # (§13.2) is why a render no longer has a line to splice into one.
        self.assertEqual([], [path for path in self.rendered.updated if path.startswith("src/BuildingBlocks/")])

    def test_everything_written_under_the_compose_directory_is_named(self):
        # The unit, and the shared files §14.1's model leaves shared. The
        # README is not one: a unit's first line describes it, and the README
        # lists the units rather than holding a row for each.
        written = [
            path
            for path in {**self.rendered.created, **self.rendered.updated}
            if path.startswith("deploy/compose/")
        ]
        self.assertEqual(
            sorted([
                UNIT,
                COMPOSE_INDEX,
                "deploy/compose/docker-compose.infra-only.yml",
                "deploy/compose/docker-compose.stress.yml",
                scaffold.composite.COMPOSITE_COMPOSE,
                "deploy/compose/.env.example",
                "deploy/compose/rabbitmq/definitions.json",
                "deploy/compose/redis/users.conf",
            ]),
            sorted(written),
        )

    def test_the_allow_list_gains_an_entry_for_every_finding_the_render_adds(self):
        # §15.1's secret scan reads the working tree, so it reads the tree this
        # leaves behind. A rendered service carries Catalog's credential-shaped
        # literals under its own fingerprints, which the render must write, or
        # the scaffolded service cannot be committed.
        gate = load_scan_gate(REPO_ROOT)
        self.assertIsNotNone(gate, f"{SCAN_GATE} is this repository's own gate")

        written = allow_list_appended(self.rendered)
        self.assertNotEqual({}, written, "the render appended to no allow-list file")

        added = []
        entries = []
        for relative, after in written.items():
            before = (REPO_ROOT / relative).read_bytes().decode("utf-8")
            self.assertTrue(after.startswith(before), f"the render rewrote {relative}")

            # The gate's own reader, which is what refuses a line that is not
            # four fields, a path with a glob in it, a rule nobody declares, a
            # reason too short to be one, or a path outside the tree the file
            # covers. Asserting no problem is asserting all five.
            existing, _ = allow_list_entries(gate, before)
            found, problems = allow_list_entries(gate, after)
            self.assertEqual([], problems, relative)
            entries.extend(found)
            added.extend(found[len(existing):])

        self.assertNotEqual([], added, "the render generated no entry at all")

        # A duplicate is a failed build from the tool that exists to prevent
        # one: `audit` reports the second entry as duplicating the first.
        keys = [entry.key() for entry in entries]
        self.assertEqual(len(set(keys)), len(keys), "a generated entry duplicates another")

        # Every entry is for a finding this render introduced. The test asks
        # about the file as it stands in the checkout, which cannot be faked:
        # a key already in it is somebody else's finding, whatever the sentence
        # says, since the reason is renamed on the way out. This repository's
        # allow-list is complete, so `TheAllowListStepDegrades` drives it red.
        for entry in added:
            if entry.path not in self.rendered.updated:
                continue                      # a created file has no "before"
            original = (REPO_ROOT / entry.path).read_bytes().decode("utf-8")
            self.assertNotIn(
                entry.key(),
                {found.key() for found in gate.scan_text(entry.path, original, gate.RULES)},
                entry.reason,
            )

    def test_no_generated_reason_carries_the_value_it_is_about(self):
        # The allow-list is walked like every other file, so a reason quoting
        # the literal reports itself — the file's own header says so. Measured
        # by running the rules over what was appended rather than by looking
        # for the values: what counts as a value is the gate's question, and a
        # search written here would be a second answer to it.
        gate = load_scan_gate(REPO_ROOT)
        written = allow_list_appended(self.rendered)
        self.assertNotEqual({}, written, "nothing was appended to judge")
        for relative, after in written.items():
            before = (REPO_ROOT / relative).read_bytes().decode("utf-8")
            appended = after[len(before):]
            self.assertEqual(
                [],
                [
                    str(finding)
                    for finding in gate.scan_text(relative, appended, gate.RULES)
                ],
                relative,
            )

    def test_every_shared_file_keeps_the_line_endings_it_had(self):
        # Not "keeps CRLF": `.gitattributes` forces that on `*.cs` only, so
        # every file edited here is CRLF on Windows and LF on the runner. The
        # rendered text has to follow the checkout, not the author's platform.
        for path, text in self.rendered.updated.items():
            # Bytes, because read_text() with no `newline` would translate the endings judged here.
            source = (REPO_ROOT / path).read_bytes().decode("utf-8")
            expected = "\r\n" if "\r\n" in source else "\n"
            stripped = text.replace(expected, "")
            self.assertNotIn("\n", stripped, path)
            self.assertNotIn("\r", stripped, path)


def template_copy_with_composite(destination: Path) -> Path:
    """The same tree, and ADR-226's composite form beside it, which `template_copy` leaves out."""
    root = template_copy(destination)
    for relative in scaffold.composite.COMPOSITE_FILES:
        (root / relative).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / relative, root / relative)
    return root


def composite_defaults(text: str) -> dict:
    """composite.json as .NET's reader takes it: JSON, with the comment lines it carries set aside."""
    import json

    return json.loads("\n".join(
        line for line in text.replace("\r\n", "\n").split("\n") if not line.lstrip().startswith("//")))


def endpoint_ports(defaults: dict) -> list[int]:
    """Every port a host listens on in the defaults, a port two hosts share twice."""
    return [
        int(endpoint["Url"].rsplit(":", 1)[1])
        for host in defaults["Hosts"].values()
        for endpoint in host["Kestrel"]["Endpoints"].values()
    ]


class JoinsTheCompositeHost(unittest.TestCase):
    """ADR-226's second form names its hosts in files nothing else reads; a render joins each.

    `HostTableTests` in `tests/Platform.Composite.Tests` is the guard these follow, test for test.
    """

    @classmethod
    def setUpClass(cls):
        cls.shapes = {"api": render(), "worker": worker(), "pure consumer": pure_consumer()}
        cls.hosts = {"api": "Api", "worker": "Worker", "pure consumer": "Worker"}

    def updated(self, shape: str, relative: str) -> str:
        return self.shapes[shape].updated[relative].replace("\r\n", "\n")

    def test_every_file_of_the_form_is_written_in_every_shape(self):
        for shape, rendered in self.shapes.items():
            for relative in scaffold.composite.COMPOSITE_FILES:
                with self.subTest(shape=shape, file=relative):
                    self.assertIn(relative, rendered.updated)
                    self.assertNotEqual(rendered.updated[relative], (REPO_ROOT / relative).read_bytes().decode("utf-8"))

    def test_every_file_keeps_its_own_line_endings(self):
        for relative in scaffold.composite.COMPOSITE_FILES:
            with self.subTest(file=relative):
                source = (REPO_ROOT / relative).read_bytes().decode("utf-8")
                expected = "\r\n" if "\r\n" in source else "\n"
                stripped = self.shapes["api"].updated[relative].replace(expected, "")
                self.assertNotIn("\n", stripped)
                self.assertNotIn("\r", stripped)

    def test_the_reference_carries_an_alias_of_its_own_among_the_services(self):
        for shape, host in self.hosts.items():
            with self.subTest(shape=shape):
                project = self.updated(shape, scaffold.composite.COMPOSITE_PROJECT).split("\n")
                reference = (
                    f'    <ProjectReference Include="..\\..\\Services\\{PROBE}\\{PROBE}.{host}\\'
                    f'{PROBE}.{host}.csproj" Aliases="{PROBE}{host}" />')
                self.assertEqual(project.count(reference), 1)
                services = [
                    match.group(1) for line in project
                    if (match := scaffold.composite.HOST_REFERENCE.fullmatch(line))]
                self.assertEqual(services, sorted(services))

    def test_the_row_is_under_the_units_name_and_ahead_of_the_gateways(self):
        for shape, host in self.hosts.items():
            with self.subTest(shape=shape):
                table = self.updated(shape, scaffold.composite.HOST_TABLE).split("\n")
                self.assertEqual(table.count(f"extern alias {PROBE}{host};"), 1)
                row = f'        new("{PROBE.lower()}-{host.lower()}", {PROBE}{host}::Program.Build),'
                self.assertEqual(table.count(row), 1)
                self.assertEqual(table[table.index(row) + 1], '        new("gateway", GatewayApi::Program.Build)')
                # The row's name is a service the rendered unit declares, which is what the guard reads.
                self.assertIn(
                    f"  {PROBE.lower()}-{host.lower()}:",
                    self.shapes[shape].created[UNIT].replace("\r\n", "\n").split("\n"))

    def test_an_api_listens_on_the_port_its_unit_publishes(self):
        defaults = composite_defaults(self.updated("api", scaffold.composite.COMPOSITE_DEFAULTS))
        self.assertEqual(
            defaults["Hosts"][f"{PROBE.lower()}-api"],
            {"Kestrel": {"Endpoints": {"Rest": {"Url": f"http://0.0.0.0:{PORT}"}}}})
        self.assertIn(f'ports: [ "127.0.0.1:{PORT}:8080" ]', self.shapes["api"].created[UNIT])

    def test_every_host_listens_on_a_port_of_its_own(self):
        for shape in self.shapes:
            with self.subTest(shape=shape):
                ports = endpoint_ports(composite_defaults(self.updated(shape, scaffold.composite.COMPOSITE_DEFAULTS)))
                self.assertEqual(len(ports), len(set(ports)))

    def test_a_worker_is_allotted_a_port_no_unit_publishes(self):
        defaults = composite_defaults(self.updated("worker", scaffold.composite.COMPOSITE_DEFAULTS))
        (name, endpoint), = defaults["Hosts"][f"{PROBE.lower()}-worker"]["Kestrel"]["Endpoints"].items()
        self.assertEqual(name, "Health")
        self.assertNotIn(int(endpoint["Url"].rsplit(":", 1)[1]), scaffold.composite.published_ports(REPO_ROOT))

    def test_the_hosts_environment_is_its_units(self):
        for shape, host in self.hosts.items():
            with self.subTest(shape=shape):
                key = f"{PROBE.lower()}-{host.lower()}"
                compose = self.updated(shape, scaffold.composite.COMPOSITE_COMPOSE).split("\n")
                unit = self.shapes[shape].created[UNIT].replace("\r\n", "\n").split("\n")
                given = scaffold.composite.environment(
                    unit,
                    *scaffold.composite.service_block(unit, f"  {key}:", UNIT),
                    UNIT)
                self.assertTrue(given, "the unit gave its host nothing, so this proves nothing")
                own = 0
                for name, value in given:
                    mine = f"      Hosts__{key}__{name}: {value}"
                    shared = f"      {name}: {value}"
                    self.assertEqual(compose.count(mine) + compose.count(shared), 1, name)
                    own += compose.count(mine)
                self.assertGreater(own, 0, "the guard asks for a key under the host's own name")

    def test_the_composite_service_waits_on_the_migrator_it_extends(self):
        compose = self.updated("api", scaffold.composite.COMPOSITE_COMPOSE)
        self.assertEqual(
            compose.count(
                f"  {PROBE.lower()}-migrator:\n"
                f"    extends: {{ file: services/{PROBE.lower()}.yml, service: {PROBE.lower()}-migrator }}\n"
                f"    depends_on:\n"
                f"      sql: {{ condition: service_healthy }}\n"),
            1)
        lines = compose.split("\n")
        start, end = scaffold.composite.service_block(lines, "  composite:", "the rendered file")
        self.assertIn(
            f"      {PROBE.lower()}-migrator: {{ condition: service_completed_successfully }}",
            lines[start:end])
        self.assertLess(lines.index(f"  {PROBE.lower()}-migrator:"), start)

    def test_an_api_s_port_is_published_and_exposed_and_a_worker_has_neither(self):
        published = f'      - "127.0.0.1:{PORT}:{PORT}"'
        self.assertEqual(self.updated("api", scaffold.composite.COMPOSITE_COMPOSE).split("\n").count(published), 1)
        exposed = [
            line for line in self.updated("api", scaffold.composite.COMPOSITE_DOCKERFILE).split("\n")
            if line.startswith("EXPOSE ")]
        self.assertEqual(len(exposed), 1)
        ports = [int(port) for port in exposed[0].split()[1:]]
        self.assertIn(PORT, ports)
        self.assertEqual(ports, sorted(ports))

        for relative in (scaffold.composite.COMPOSITE_COMPOSE, scaffold.composite.COMPOSITE_DOCKERFILE):
            before = (REPO_ROOT / relative).read_bytes().decode("utf-8").replace("\r\n", "\n").split("\n")
            after = self.updated("worker", relative).split("\n")
            for line in ("    ports:", "EXPOSE"):
                self.assertEqual(
                    [found for found in after if found.startswith(("      - ", line))],
                    [found for found in before if found.startswith(("      - ", line))])

    def test_the_image_copies_every_project_the_host_references(self):
        # The closure, read from the rendered project files rather than listed: a reference the template
        # gains is a line the image owes, and its restore fails without it.
        for shape, host in self.hosts.items():
            with self.subTest(shape=shape):
                created = self.shapes[shape].created
                root = f"src/Services/{PROBE}"
                closure, pending = set(), [f"{root}/{PROBE}.{host}/{PROBE}.{host}.csproj"]
                while pending:
                    project = pending.pop()
                    if project in closure:
                        continue
                    closure.add(project)
                    for reference in re.findall(r'<ProjectReference Include="([^"]+)"', created[project]):
                        path = PurePosixPath(project).parent
                        for part in reference.replace("\\", "/").split("/"):
                            path = path.parent if part == ".." else path / part
                        if path.as_posix() in created:
                            pending.append(path.as_posix())
                self.assertGreater(len(closure), 1, "the host references nothing, so this proves nothing")

                dockerfile = self.updated(shape, scaffold.composite.COMPOSITE_DOCKERFILE).split("\n")
                copied = {
                    f"src/Services/{match.group(1)}" for line in dockerfile
                    if (match := scaffold.composite.PROJECT_COPY.fullmatch(line)) and match.group(1).startswith(PROBE)}
                self.assertEqual(copied, closure)

    def test_a_second_and_a_third_host_join_beside_the_first(self):
        # CI's `scaffold-build` renders all three shapes into one checkout.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_composite(Path(directory))
            apply(root, plan(root, PROBE, PORT, MIGRATION_ID))
            apply(root, plan(root, SECOND_PROBE, None, MIGRATION_ID, host=new_service.WORKER_HOST))
            apply(root, plan(root, "Xray", None, MIGRATION_ID, host=new_service.WORKER_HOST, pure_consumer=True))

            defaults = composite_defaults(
                (root / scaffold.composite.COMPOSITE_DEFAULTS).read_bytes().decode("utf-8"))
            for host in ("zulu-api", "yankee-worker", "xray-worker"):
                self.assertIn(host, defaults["Hosts"])
            ports = endpoint_ports(defaults)
            self.assertEqual(len(ports), len(set(ports)))
            table = (root / scaffold.composite.HOST_TABLE).read_bytes().decode("utf-8")
            aliases = re.findall(r"(?m)^extern alias (\w+);", table)
            self.assertEqual(aliases, sorted(aliases))
            self.assertEqual(len(aliases), len(re.findall(r'(?m)^        new\("', table)))

    def test_a_host_already_in_the_form_is_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_composite(Path(directory))
            first = plan(root, PROBE, PORT, MIGRATION_ID)
            for relative in scaffold.composite.COMPOSITE_FILES:
                with self.subTest(file=relative):
                    original = (root / relative).read_bytes()
                    (root / relative).write_bytes(first.updated[relative].encode("utf-8"))
                    with self.assertRaises(ScaffoldError) as raised:
                        plan(root, PROBE, PORT, MIGRATION_ID)
                    self.assertIn(relative, str(raised.exception))
                    (root / relative).write_bytes(original)

    def test_a_port_another_host_listens_on_is_refused(self):
        # A worker's port is in the defaults and in no unit, so the unit check alone would pass it.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_composite(Path(directory))
            apply(root, worker(SECOND_PROBE, repo_root=root))
            defaults = composite_defaults((root / scaffold.composite.COMPOSITE_DEFAULTS).read_text(encoding="utf-8"))
            (endpoint,) = defaults["Hosts"][f"{SECOND_PROBE.lower()}-worker"]["Kestrel"]["Endpoints"].values()
            port = int(endpoint["Url"].rsplit(":", 1)[1])
            self.assertNotIn(port, scaffold.composite.published_ports(root), "a unit publishes it: proves nothing")
            with self.assertRaises(ScaffoldError) as raised:
                render(port=port, repo_root=root)
        self.assertIn(scaffold.composite.COMPOSITE_DEFAULTS, str(raised.exception))

    def test_a_tree_without_the_composite_host_renders_without_it(self):
        with tempfile.TemporaryDirectory() as directory:
            rendered = render(repo_root=template_copy(Path(directory)))
        self.assertEqual([path for path in rendered.updated if "omposite" in path], [])

    def test_a_form_missing_one_of_its_files_is_refused_naming_it(self):
        for relative in scaffold.composite.COMPOSITE_FILES:
            with self.subTest(file=relative), tempfile.TemporaryDirectory() as directory:
                root = template_copy_with_composite(Path(directory))
                (root / relative).unlink()
                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root)
                self.assertIn(relative, str(raised.exception))

    def test_a_moved_anchor_is_refused_naming_its_file(self):
        composite = scaffold.composite
        # The template's own lines, which Catalog's removal takes and a render then does not read.
        template = () if frozen(REPO_ROOT) else (
            (composite.COMPOSITE_PROJECT, 'Aliases="CatalogApi"', 'Aliases="Catalogue"'),
            (composite.HOST_TABLE, "extern alias CatalogApi;", "extern alias Catalogue;"),
            (composite.HOST_TABLE, 'new("catalog-api", CatalogApi::', 'new("catalogue", CatalogApi::'),
            (composite.COMPOSITE_DOCKERFILE, "COPY src/Services/Catalog/Catalog.Infrastructure/", "COPY src/Catalog/"),
            (composite.COMPOSITE_COMPOSE, "service: catalog-migrator }", "service: catalogue-migrator }"),
            (composite.COMPOSITE_COMPOSE, "      catalog-migrator: { condition:", "      catalogue: { condition:"),
        )
        moved = (
            *template,
            (composite.HOST_TABLE, "GatewayApi::Program.Build)", "GatewayApi::Program.Build),"),
            # Appended, since the anchor is the file's end: the last host's subtree closing `Hosts`.
            (composite.COMPOSITE_DEFAULTS, None, "// A line after the last brace.\n"),
            (composite.COMPOSITE_DEFAULTS, '"Health"', '"Probe"'),
            (composite.COMPOSITE_DOCKERFILE, "EXPOSE ", "# EXPOSE "),
            (composite.COMPOSITE_COMPOSE, "  composite:", "  everything:"),
            (composite.COMPOSITE_COMPOSE, "Hosts__gateway__", "Hosts__edge__"),
            (composite.COMPOSITE_COMPOSE, "    ports:", "    expose:"),
        )
        with tempfile.TemporaryDirectory() as directory:
            base = template_copy_with_composite(Path(directory) / "base")
            # So a worker's endpoint is there whatever service the tree has.
            apply(base, worker(SECOND_PROBE, base))
            for number, (relative, old, new) in enumerate(moved):
                with self.subTest(file=relative, anchor=old):
                    root = Path(directory) / str(number)
                    shutil.copytree(base, root)
                    text = (root / relative).read_bytes().decode("utf-8")
                    if old is not None:
                        self.assertIn(old, text, "the case, not the render")
                    (root / relative).write_bytes(
                        (text + new if old is None else text.replace(old, new)).encode("utf-8"))

                    # A worker, whose port the `Health` endpoints allot; every other anchor is any shape's.
                    with self.assertRaises(ScaffoldError) as raised:
                        worker(repo_root=root) if old == '"Health"' else render(repo_root=root)
                    self.assertIn(relative, str(raised.exception))

    def test_a_host_that_ships_settings_is_refused(self):
        # The render omits the template's appsettings.json; one that kept it owes a HostSettings line.
        created = dict(self.shapes["api"].created)
        settings = f"src/Services/{PROBE}/{PROBE}.Api/appsettings.json"
        self.assertNotIn(settings, created)
        created[settings] = "{}"
        with self.assertRaises(ScaffoldError) as raised:
            scaffold.composite.update_project(REPO_ROOT, Names(PROBE), created)
        self.assertIn("HostSettings", str(raised.exception))


class RendersOnEitherCheckout(unittest.TestCase):
    """The template's line endings depend on the platform, and the script must not.

    `.gitattributes` forces CRLF on `*.cs`; the `.csproj`, `.slnx`, Markdown
    and top-level Compose files follow the checkout. These tests render both.
    """

    @staticmethod
    def rewrite(root: Path, newline: str, only: str | None = None) -> None:
        for path in root.rglob("*"):
            if not path.is_file() or (only and Path(path.name.removesuffix(SUFFIX)).suffix != only):
                continue
            raw = path.read_bytes()
            path.write_bytes(raw.replace(b"\r\n", b"\n").replace(b"\n", newline.encode()))

    def test_a_checkout_whose_shared_files_are_lf(self):
        # The Ubuntu runner: C# CRLF by attribute, everything else LF.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            self.rewrite(root, "\n")
            self.rewrite(root, "\r\n", only=".cs")

            rendered = plan(root, "Zulu", PORT, MIGRATION_ID)

            csproj = rendered.created[
                "src/Services/Zulu/Zulu.Application/Zulu.Application.csproj"
            ]
            self.assertNotIn("\r", csproj, "an LF template must render LF")
            program = rendered.created["src/Services/Zulu/Zulu.Api/Program.cs"]
            self.assertNotIn("\n", program.replace("\r\n", ""), "C# is CRLF by attribute")
            self.assertNotIn("\r", rendered.updated["Platform.slnx"])

    def test_a_checkout_whose_files_are_all_crlf(self):
        # The Windows developer machine, where core.autocrlf converts on the
        # way out and every file arrives CRLF.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            self.rewrite(root, "\r\n")

            rendered = plan(root, "Zulu", PORT, MIGRATION_ID)

            for path, text in {**rendered.created, **rendered.updated}.items():
                self.assertNotIn("\n", text.replace("\r\n", ""), path)

    def test_the_marker_follows_the_template_s_own_c_sharp(self):
        # The one generated file with no template beside it to take endings
        # from. It takes C#'s, observed rather than assumed.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            self.rewrite(root, "\n")

            rendered = plan(root, "Zulu", PORT, MIGRATION_ID)

            marker = rendered.created["src/Services/Zulu/Zulu.Domain/AssemblyMarker.cs"]
            self.assertNotIn("\r", marker)


class RendersASecondServiceBesideTheFirst(unittest.TestCase):
    """Two scaffolds into one checkout, which is the whole point of the tool.

    A second run's extraction must not copy the first service's Compose pair
    and `.env.example` variables again.
    """

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        root = template_copy(Path(self.directory.name))
        apply(root, plan(root, PROBE, PORT, MIGRATION_ID))
        self.root = root
        # A second free port, spelt relative to the first so the pair moves
        # together when a real service takes one of them.
        self.second = plan(root, SECOND_PROBE, SECOND_PORT, "20260810120000")

    def tearDown(self):
        self.directory.cleanup()

    def test_every_compose_service_key_is_unique(self):
        # Across the whole model rather than one file, which is what the split
        # changed about this check: two units may each be well formed and still
        # declare one key twice between them, and Compose reads them as one
        # model. The second render's own unit is a value, the first's is on
        # disk, so the union is read from both.
        model = dict(self.second.created)
        for unit in (self.root / "deploy/compose/services").glob("*.yml"):
            relative = unit.relative_to(self.root).as_posix()
            model.setdefault(relative, unit.read_text(encoding="utf-8"))

        keys = [
            key
            for path, body in model.items()
            if path.startswith("deploy/compose/")
            for key in re.findall(r"^  ([a-z0-9][a-z0-9-]*):$", body.replace("\r\n", "\n"), re.M)
        ]
        self.assertEqual(sorted(set(keys)), sorted(keys), keys)
        for expected in ("web-bff", "zulu-api", "yankee-api"):
            self.assertIn(expected, keys)

    def test_each_service_declares_its_connection_variables_once(self):
        env = self.second.updated["deploy/compose/.env.example"].replace("\r\n", "\n")
        for service in ("BFF", "ZULU", "YANKEE"):
            self.assertEqual(1, env.count(f"# {service}_CONNECTION="), service)
            self.assertEqual(1, env.count(f"# {service}_MIGRATOR_CONNECTION="), service)

    def test_the_new_unit_is_included_after_the_services_already_there(self):
        index = self.second.updated[COMPOSE_INDEX].replace("\r\n", "\n").split("\n")
        self.assertLess(index.index("  - services/zulu.yml"), index.index("  - services/yankee.yml"))
        self.assertEqual(index[-2], "  - services/yankee.yml", index[-4:])
        self.assertIn(SECOND_UNIT, self.second.created)

    def test_the_override_gains_one_entry_per_service(self):
        override = self.second.updated["deploy/compose/docker-compose.infra-only.yml"]
        self.assertEqual(1, override.count("  yankee-api:"))
        self.assertEqual(1, override.count("  zulu-api:"))

    def test_the_second_service_cannot_be_the_first_under_another_casing(self):
        # Rejecting `CATALOG` closed the template alias and not the general
        # case: after Zulu exists, `ZULU` is a distinct directory on a
        # case-sensitive filesystem and renders the same lower-cased Compose
        # keys. PORT + 2, not a service-range literal, because the raise is
        # about the name and a literal would let the port pass the test.
        for alias in ("ZULU", "zulu", "ZuLu"):
            with self.assertRaises(ScaffoldError):
                plan(self.root, alias, PORT + 2, "20260810120000")

    def test_the_solution_still_sorts_with_two_services_in_it(self):
        solution = self.second.updated["Platform.slnx"]
        services = re.findall(r'<Folder Name="/src/Services/([^/]+)/">', solution)

        # Sortedness is the property, and the two probes being present keeps
        # the assertion from being vacuous. The set is not listed literally, so
        # a later service does not break it.
        self.assertEqual(sorted(services), services)
        self.assertIn("Yankee", services)
        self.assertIn("Zulu", services)


class TheAllowListStep(unittest.TestCase):
    """§15.1's gate over a tree the render can actually be applied to.

    Each test needs a root of its own: the degradation pair needs one with
    `.github/` and one without, and the rest need a render written to disk.
    """

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = template_copy_with_gate(Path(self.directory.name))
        self.gate = load_scan_gate(self.root)

    def tearDown(self):
        self.directory.cleanup()

    def allow_list(self) -> dict[str, str]:
        return allow_list_files(self.root)

    def parse_all(self, files: dict[str, str]) -> tuple[list, list[str]]:
        """Every entry across a set of allow-list files, and every complaint."""
        entries, problems = [], []
        for relative, body in sorted(files.items()):
            found, said = allow_list_entries(self.gate, body)
            entries.extend(found)
            problems.extend(said)
        return entries, problems

    def test_a_root_without_the_gate_writes_no_entry(self):
        # The only root in this class without `.github/`, and the only one the
        # step is allowed to be silent about.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            rendered = plan(root, PROBE, PORT, MIGRATION_ID)

            self.assertIsNone(load_scan_gate(root))
            self.assertEqual({}, allow_list_appended(rendered))

    def test_the_same_render_with_the_gate_beside_it_writes_the_entries(self):
        existing, _ = self.parse_all(self.allow_list())

        rendered = plan(self.root, PROBE, PORT, MIGRATION_ID)

        written = allow_list_appended(rendered)
        self.assertNotEqual({}, written)
        # More than one file, which is the split's own property: a render
        # writes a Compose unit and a test fixture, and those are two trees.
        self.assertGreater(len(written), 1, sorted(written))
        entries, problems = self.parse_all({**self.allow_list(), **written})
        self.assertEqual([], problems)
        self.assertGreater(len(entries), len(existing))

    def test_a_rendered_service_passes_the_secret_scan(self):
        # §4.5 claims the script produces a service that builds and passes its
        # tests, and a service a mandatory CI job refuses is neither. The scan
        # runs over the applied tree with the gate's own walk, because
        # `scan_tree` reads what is on disk, which is what CI reads.
        apply(self.root, plan(self.root, PROBE, PORT, MIGRATION_ID))

        entries, problems = self.parse_all(self.allow_list())
        self.assertEqual([], problems)
        findings, scanned = self.gate.scan_tree(self.root, self.gate.RULES)

        # Positive controls, and neither is decoration: a walk that read
        # nothing and a scanner that matched nothing both satisfy the
        # assertion below over an empty list, and both report a tree as clean
        # without having looked at it. This is the gate's own argument in
        # `main`, which refuses a clean report over an empty subject.
        self.assertGreater(scanned, 0, "the walk read no files")
        self.assertNotEqual([], findings, "the gate matched nothing in the applied tree")

        accepted = {entry.key() for entry in entries}
        self.assertEqual([], [str(finding) for finding in findings if finding.key() not in accepted])

    def test_a_second_service_appends_beside_the_first(self):
        # Two renders into one checkout, which is what the tool is for. The
        # allow-list accumulates a block per service as the Compose index
        # accumulates a line per service; a second run that rewrote it would
        # take the first service's entries away and turn the gate red.
        apply(self.root, plan(self.root, PROBE, PORT, MIGRATION_ID))
        first = self.allow_list()

        second = plan(self.root, SECOND_PROBE, SECOND_PORT, "20260810120000")

        written = allow_list_appended(second)
        self.assertNotEqual({}, written)
        for relative, after in written.items():
            self.assertTrue(
                after.startswith(first[relative]),
                f"the second render rewrote {relative}")

        entries, problems = self.parse_all({**first, **written})
        self.assertEqual([], problems)
        paths = {entry.path for entry in entries}
        self.assertIn(f"tests/{PROBE}.Api.Tests/HostSmokeTests.cs", paths)
        self.assertIn(f"tests/{SECOND_PROBE}.Api.Tests/HostSmokeTests.cs", paths)

        keys = [entry.key() for entry in entries]
        self.assertEqual(len(set(keys)), len(keys), "the second render duplicated an entry")

    def test_an_entry_goes_to_the_child_file_when_a_tree_is_split_further(self):
        # The scaffold's own longest-prefix routing decides which allow-list file
        # a render writes to; the gate's tests exercise the gate's copy of the
        # rule. The child file sorts after the parent, so a first-match
        # implementation would pick it by accident and this suite goes red.
        allowed = self.root / SCAN_ALLOW_LIST
        deploy = allowed / "deploy.txt"
        body = deploy.read_text(encoding="utf-8").split("\n")

        header = [line for line in body if not line.strip() or line.startswith("#")]
        entries = [line for line in body if line.strip() and not line.startswith("#")]
        child = [line for line in entries if line.startswith("deploy/compose/")]
        parent = [line for line in entries if not line.startswith("deploy/compose/")]
        self.assertNotEqual([], child, "the fixture found nothing to move")

        deploy.write_text("\n".join(header + parent) + "\n", encoding="utf-8", newline="\n")
        (allowed / "deploy_compose.txt").write_text(
            "# covers: deploy/compose/\n\n" + "\n".join(child) + "\n",
            encoding="utf-8",
            newline="\n")

        # The fixture has to be a tree the gate already accepts, or the render
        # refuses for that reason instead and this test proves nothing.
        _, problems = self.parse_all(self.allow_list())
        self.assertEqual([], problems, "the split fixture does not itself parse")

        written = allow_list_appended(plan(self.root, PROBE, PORT, MIGRATION_ID))

        unit = f"deploy/compose/services/{PROBE.lower()}.yml"
        landed = {
            relative: [
                line for line in body.split("\n") if line.startswith(unit)
            ]
            for relative, body in written.items()
        }
        self.assertNotEqual(
            [],
            landed.get(f"{SCAN_ALLOW_LIST}/deploy_compose.txt", []),
            f"the unit's entries did not reach the child file: {sorted(written)}")
        self.assertEqual(
            [],
            landed.get(f"{SCAN_ALLOW_LIST}/deploy.txt", []),
            "the parent file kept entries the child tree owns")

    def test_a_render_never_explains_a_finding_it_did_not_introduce(self):
        # Ownership of an allow-list entry is decided by path, rule and marker,
        # and none of the three names the service being rendered: an empty marker
        # matches every line. A render whose allow-list lost an earlier service's
        # entry must not clear that finding with a sentence naming itself.
        apply(self.root, plan(self.root, PROBE, PORT, MIGRATION_ID))

        # A bad merge, a hand edit or a partial checkout loses the entry and
        # the first service's hash is unexplained again. The broker account's
        # entry is under `deploy/`, found by searching, since which file
        # covers which tree is the allow-list's own declaration.
        damaged = next(
            relative for relative, body in self.allow_list().items()
            if any(
                line.startswith("deploy/compose/rabbitmq/definitions.json")
                and PROBE in line
                for line in body.splitlines()
            )
        )
        lines = self.allow_list()[damaged].splitlines()
        orphaned = [
            line for line in lines
            if line.startswith("deploy/compose/rabbitmq/definitions.json") and PROBE in line
        ]
        self.assertEqual(1, len(orphaned), "the fixture found no entry to remove")
        stolen = orphaned[0].split("|")[2].strip()
        (self.root / damaged).write_bytes(
            ("\n".join(line for line in lines if line != orphaned[0]) + "\n").encode("utf-8"))

        second = plan(self.root, SECOND_PROBE, SECOND_PORT, "20260810120000")

        # By key difference, never by a tail slice. Entries are read file by
        # file in sorted order, so a render that appends to `deploy` and to
        # `tests` inserts inside the combined list, and `entries[len(before):]`
        # would hand this test unrelated entries and omit the stolen
        # fingerprint it exists to catch.
        before, _ = self.parse_all(self.allow_list())
        written = allow_list_appended(second)
        entries, problems = self.parse_all({**self.allow_list(), **written})
        self.assertEqual([], problems)
        seen = {entry.key() for entry in before}
        added = [entry for entry in entries if entry.key() not in seen]
        self.assertNotEqual([], added, "the second render generated nothing")

        # The named half: the first service's fingerprint, under the second
        # service's name.
        for entry in added:
            self.assertNotEqual(stolen, entry.fingerprint, entry.reason)

        # And the general half, which is the rule rather than the instance: a
        # key the file already carried is not this render's to explain.
        for entry in added:
            if entry.path not in second.updated:
                continue                      # a created file has no "before"
            original = (self.root / entry.path).read_bytes().decode("utf-8")
            self.assertNotIn(
                entry.key(),
                {found.key() for found in self.gate.scan_text(entry.path, original, self.gate.RULES)},
                entry.reason,
            )


def worker(name: str = PROBE, repo_root: Path = REPO_ROOT) -> Plan:
    return plan(repo_root, name, None, MIGRATION_ID, host=new_service.WORKER_HOST)


class RendersAWorker(unittest.TestCase):
    """§4.1's second host shape: no API, and §13.5's endpoint the only listener."""

    @classmethod
    def setUpClass(cls):
        cls.rendered = worker()

    def test_the_host_project_is_a_worker_and_there_is_no_api(self):
        self.assertIn(f"src/Services/{PROBE}/{PROBE}.Worker/{PROBE}.Worker.csproj", self.rendered.created)
        self.assertIn(f"tests/{PROBE}.Worker.Tests/{PROBE}.Worker.Tests.csproj", self.rendered.created)
        for path in self.rendered.created:
            self.assertNotIn(f"{PROBE}.Api", path)

    def test_the_redis_key_pattern_follows_the_host(self):
        # A worker's ApplicationName is its Worker project, so its keys are prefixed with that (§8.3).
        users = self.rendered.updated["deploy/compose/redis/users.conf"].replace("\r\n", "\n")
        mine = [line for line in users.split("\n") if line.startswith("user zulu-svc ")]
        self.assertEqual(1, len(mine))
        self.assertIn(f" ~{PROBE}.Worker:* ", mine[0])

    def test_the_fixture_and_the_entry_point_follow_the_host(self):
        factory = f"tests/{PROBE}.TestSupport/{PROBE}WorkerFactory.cs"
        self.assertIn(factory, self.rendered.created)
        # `public class`, not `public sealed`: the template's factory is
        # unsealed, so a render cannot produce a sealed one.
        self.assertIn(f"public class {PROBE}WorkerFactory", self.rendered.created[factory])
        dockerfile = f"src/Services/{PROBE}/{PROBE}.Worker/Dockerfile"
        self.assertIn(f'ENTRYPOINT ["dotnet", "{PROBE}.Worker.dll"]', self.rendered.created[dockerfile])

    def test_the_host_serves_the_health_endpoint_and_nothing_else(self):
        program = self.rendered.created[f"src/Services/{PROBE}/{PROBE}.Worker/Program.cs"]
        self.assertIn("app.MapCommonHealthEndpoints();", program)
        self.assertNotIn("MapOpenApi", program)
        self.assertNotIn("AddOpenApi", program)
        self.assertNotIn("AddCommonOpenApi", program)
        # Kestrel stays bound (§15.3), so the host is still a WebApplication
        # and the middleware §11.2 requires is still on it.
        self.assertIn("HostPlacement.CreateBuilder<Program>", program)
        self.assertIn("app.UseAuthentication();", program)

    def test_the_host_project_carries_no_openapi_package(self):
        csproj = self.rendered.created[
            f"src/Services/{PROBE}/{PROBE}.Worker/{PROBE}.Worker.csproj"]
        self.assertNotIn("Microsoft.AspNetCore.OpenApi", csproj)
        # And it is still a web project, for §13.5's endpoint.
        self.assertIn("Microsoft.NET.Sdk.Web", csproj)

    def test_the_host_suite_asks_for_no_openapi_document(self):
        # On a host that maps no document, the template's request for it is the
        # 404 the suite's own unknown-path test asserts, so the copy would be red.
        smoke = self.rendered.created[f"tests/{PROBE}.Worker.Tests/HostSmokeTests.cs"]
        self.assertNotIn("/openapi", smoke)
        self.assertNotIn("OpenApi_document", smoke)
        self.assertNotIn("OpenAPI document", smoke)
        # The probe tests and the authenticated factory stay: the patch takes
        # the two tests and not the file's tail.
        self.assertIn("An_unknown_path_is_a_404_to_a_caller(", smoke)
        self.assertIn("class AuthenticatedUnreachableFactory", smoke)
        # Nor does it compare one with a record, which this render does not carry.
        self.assertNotIn(f"tests/{PROBE}.Worker.Tests/openapi.json", self.rendered.created)
        examples = self.rendered.created[f"tests/{PROBE}.Worker.Tests/RequestExampleRuleTests.cs"]
        self.assertNotIn("OpenApiRecord", examples)

    def test_the_compose_pair_is_migrator_and_worker_and_publishes_no_port(self):
        unit = self.rendered.created[UNIT].replace("\r\n", "\n")
        declared = [line for line in unit.split("\n") if new_service.SERVICE_KEY.fullmatch(line)]
        self.assertEqual(declared, [f"  {PROBE.lower()}-migrator:", f"  {PROBE.lower()}-worker:"])
        self.assertNotIn("ports:", unit)

    def test_the_healthcheck_runs_the_worker_s_own_dll(self):
        unit = self.rendered.created[UNIT].replace("\r\n", "\n")
        self.assertIn(f'test: [ "CMD", "dotnet", "{PROBE}.Worker.dll", "--probe" ]', unit)

    def test_the_infra_only_override_excludes_the_worker_half(self):
        override = self.rendered.updated["deploy/compose/docker-compose.infra-only.yml"]
        self.assertIn(
            f"  {PROBE.lower()}-worker:\n    profiles: [ \"excluded\" ]\n",
            override.replace("\r\n", "\n"))

    def test_the_stress_override_samples_the_worker_half(self):
        override = self.rendered.updated["deploy/compose/docker-compose.stress.yml"]
        self.assertIn(
            f"  {PROBE.lower()}-worker:\n    environment:\n      <<: *trace-sampling\n",
            override.replace("\r\n", "\n"))

    def test_the_solution_folder_holds_the_worker_and_its_suite(self):
        solution = self.rendered.updated["Platform.slnx"]
        self.assertIn(
            f'<Project Path="src/Services/{PROBE}/{PROBE}.Worker/{PROBE}.Worker.csproj" />',
            solution)
        self.assertIn(
            f'<Project Path="tests/{PROBE}.Worker.Tests/{PROBE}.Worker.Tests.csproj" />',
            solution)


class EveryGateSeesTheWorkerRender(unittest.TestCase):
    """The worker render's projects are inside every gate's own selector."""

    @classmethod
    def setUpClass(cls):
        cls.rendered = worker()
        cls.paths = sorted({**cls.rendered.created, **cls.rendered.updated})

    def test_the_render_is_the_nine_projects_the_suite_is_about(self):
        # The floor. A render that produced no project file would satisfy every
        # assertion below by having nothing for a gate to miss.
        projects = [p for p in self.rendered.created if p.endswith(".csproj")]
        self.assertEqual(len(projects), 9, projects)

    def test_the_licence_gate_walks_every_rendered_project_file(self):
        # The gate's own walk over a tree the render was applied to, so its
        # skipped directories are exercised rather than its suffix list alone.
        gate = gate_module("licence-gate", "licence_gate.py")
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            apply(root, plan(root, PROBE, None, MIGRATION_ID, host=new_service.WORKER_HOST))
            walked = {path.relative_to(root).as_posix() for path in gate.find_projects(root)}
        rendered = [p for p in self.rendered.created if p.endswith(".csproj")]
        self.assertTrue(rendered)
        for path in rendered:
            self.assertIn(path, walked, f"{path} is outside the licence gate's walk")

    def test_the_secret_scan_s_allow_list_covers_every_rendered_tree(self):
        gate = load_scan_gate(REPO_ROOT)
        covers = new_service.allow_list_trees(REPO_ROOT, gate)
        for path in self.paths:
            # A file at the repository root is outside every tree the
            # allow-list declares, and that is the design: Platform.slnx, the
            # one root file a render updates, holds nothing to suppress.
            if "/" not in path:
                continue
            self.assertTrue(
                any(gate.covers_path(prefix, path) for prefix in covers),
                f"no allow-list file covers {path}, so an entry for it would have nowhere to go")

        # Not vacuous: without this the loop above would pass over a render
        # that produced nothing but root files.
        self.assertTrue([p for p in self.paths if "/" in p])

    def test_the_comment_gate_reads_every_rendered_source_file(self):
        gate = comment_gate_module()
        # The gate's own dispatch, over every created file. A Dockerfile and a
        # JSON document are the two it reads nothing in, by its own design.
        unread = [p for p in self.rendered.created if gate.reader_for(p) is None]
        self.assertTrue(len(unread) < len(self.rendered.created))
        for path in unread:
            self.assertTrue(
                PurePosixPath(path).name == "Dockerfile" or path.endswith(".json"),
                f"{path} carries comments the gate has no reader for")

    def test_the_coverage_filter_matches_the_rendered_domain_assembly(self):
        module_path = coverage_filter()
        self.assertRegex(f"{PROBE}.Domain", module_path)

    def test_the_architecture_gates_name_the_rendered_assemblies(self):
        # §4.2's gates need a type per project, and the render's is the marker
        # written to be deleted. Each suite has to NAME it, or the gate is
        # judging whatever assembly happened to be loaded.
        for suite in ("Domain.Tests", "Application.Tests", f"{new_service.WORKER_HOST}.Tests"):
            body = self.rendered.created[f"tests/{PROBE}.{suite}/ArchitectureTests.cs"]
            self.assertIn("typeof(AssemblyMarker).Assembly", body, suite)
        self.assertIn(f"src/Services/{PROBE}/{PROBE}.Domain/AssemblyMarker.cs", self.rendered.created)

    def test_the_pipeline_gate_would_see_both_rendered_dockerfiles(self):
        dockerfiles = [p for p in self.rendered.created if p.endswith("/Dockerfile")]
        self.assertEqual(len(dockerfiles), 2, dockerfiles)
        # The gate walks src/ for every file named Dockerfile and reads each
        # matrix entry back against it, so what a render owes is a Dockerfile
        # under src/ in the host's and the migrator's own directory.
        self.assertEqual(
            sorted(PurePosixPath(p).parent.name for p in dockerfiles if p.startswith("src/")),
            [f"{PROBE}.Migrator", f"{PROBE}.{new_service.WORKER_HOST}"])


def pure_consumer(name: str = PROBE, repo_root: Path = REPO_ROOT) -> Plan:
    return plan(repo_root, name, None, MIGRATION_ID, host=new_service.WORKER_HOST, pure_consumer=True)


class RendersAPureConsumer(unittest.TestCase):
    """§4.1's third shape: a Worker with no Domain project, no outbox and nothing to publish."""

    @classmethod
    def setUpClass(cls):
        cls.rendered = pure_consumer()
        cls.prefix = f"src/Services/{PROBE}/{PROBE}.Infrastructure/Persistence/Migrations"

    def created(self, path: str) -> str:
        return self.rendered.created[path].replace("\r\n", "\n")

    def test_it_writes_seven_projects_and_no_domain(self):
        projects = sorted(p for p in self.rendered.created if p.endswith(".csproj"))
        self.assertEqual(
            [
                f"src/Services/{PROBE}/{PROBE}.Application/{PROBE}.Application.csproj",
                f"src/Services/{PROBE}/{PROBE}.Infrastructure/{PROBE}.Infrastructure.csproj",
                f"src/Services/{PROBE}/{PROBE}.Migrator/{PROBE}.Migrator.csproj",
                f"src/Services/{PROBE}/{PROBE}.Worker/{PROBE}.Worker.csproj",
                f"tests/{PROBE}.Application.Tests/{PROBE}.Application.Tests.csproj",
                f"tests/{PROBE}.TestSupport/{PROBE}.TestSupport.csproj",
                f"tests/{PROBE}.Worker.Tests/{PROBE}.Worker.Tests.csproj",
            ],
            projects)
        for path, text in self.rendered.created.items():
            self.assertNotIn(f"{PROBE}.Domain", path)
            self.assertNotIn(f"{PROBE}.Domain", text, path)

    def test_nothing_rendered_names_the_outbox_the_mapper_or_the_collector(self):
        # Type names rather than the word, which a comment may use to say there is none,
        # and the service's code rather than its suites, which name one to assert its absence.
        for path, text in ((p, t) for p, t in self.rendered.created.items() if p.startswith("src/")):
            for name in (
                "OutboxDispatcher",
                "OutboxPublisher",
                "OutboxMessage",
                "OutboxMetrics",
                "OutboxTable",
                "OutboxJson",
                "MessageTypeMap",
                "MessageTypeSource",
                "IntegrationEventMapper",
                "DomainEventCollector",
                "AssemblyMarker",
                "AddDomainEventDispatcher"
            ):
                self.assertNotIn(name, text, f"{path} names {name}")

    def test_the_infrastructure_references_dapper_only_if_it_uses_it(self):
        # Both sides: Common.Infrastructure carries Dapper transitively, so a rendered build would miss a user.
        prefix = f"src/Services/{PROBE}/{PROBE}.Infrastructure/"
        self.assertNotIn('PackageReference Include="Dapper"', self.created(f"{prefix}{PROBE}.Infrastructure.csproj"))
        users = [p for p, t in self.rendered.created.items() if p.startswith(prefix) and "using Dapper;" in t]
        self.assertEqual([], users)

    def test_it_keeps_the_inbox_the_purge_the_migrator_the_probes_and_the_bus(self):
        infrastructure = self.created(f"src/Services/{PROBE}/{PROBE}.Infrastructure/DependencyInjection.cs")
        self.assertIn("services.AddSingleton(new InboxTable(schema));", infrastructure)
        self.assertIn("services.AddSingleton(new IdempotencyMarkerTable(schema));", infrastructure)
        context = self.created(f"src/Services/{PROBE}/{PROBE}.Infrastructure/Persistence/{PROBE}DbContext.cs")
        self.assertIn("modelBuilder.ApplyConfiguration(new InboxMessageConfiguration(schema));", context)
        self.assertIn("modelBuilder.ApplyConfiguration(new IdempotencyMarkerConfiguration(schema));", context)
        self.assertIn("services.AddHostedService<RetentionPurgeService>();", infrastructure)
        self.assertIn("services.AddHostedService<MetricsInitialiser>();", infrastructure)
        self.assertIn("services.AddMassTransitMessaging(configuration);", infrastructure)
        program = self.created(f"src/Services/{PROBE}/{PROBE}.Worker/Program.cs")
        self.assertIn("app.MapCommonHealthEndpoints();", program)
        self.assertIn(f"src/Services/{PROBE}/{PROBE}.Migrator/MigratorHost.cs", self.rendered.created)

    def test_the_application_registers_the_dispatcher_that_stages_nothing(self):
        application = self.created(f"src/Services/{PROBE}/{PROBE}.Application/DependencyInjection.cs")
        self.assertIn("services.AddScoped<IDomainEventDispatcher, NoDomainEventDispatcher>();", application)
        self.assertIn(
            "internal sealed class NoDomainEventDispatcher : IDomainEventDispatcher",
            self.created(f"src/Services/{PROBE}/{PROBE}.Application/NoDomainEventDispatcher.cs"))
        self.assertNotIn("IIntegrationEventMapper", application)
        # The command pipeline stays, and TransactionBehavior is what needs a dispatcher at all.
        self.assertIn("typeof(TransactionBehavior<,>)", application)

    def test_the_initialiser_forces_what_the_service_still_registers(self):
        initialiser = self.created(
            f"src/Services/{PROBE}/{PROBE}.Infrastructure/Observability/MetricsInitialiser.cs")
        self.assertIn("public MetricsInitialiser(MessagingMetrics messaging, RequestMetrics requests)", initialiser)

    def test_the_migrations_build_the_inbox_and_the_markers_and_no_outbox(self):
        migrations = sorted(p for p in self.rendered.created if p.startswith(self.prefix))
        self.assertEqual(13, len(migrations), migrations)
        for path in migrations:
            self.assertNotRegex(PurePosixPath(path).name, r"_AddOutbox", path)
            self.assertNotIn("OutboxMessage", self.rendered.created[path], path)

    def test_the_snapshot_is_the_model_ef_would_write_for_a_pure_consumer(self):
        snapshot = self.created(f"{self.prefix}/{PROBE}DbContextModelSnapshot.cs")
        self.assertEqual(2, snapshot.count("modelBuilder.Entity("))
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Inbox.InboxMessage"', snapshot)
        self.assertIn('modelBuilder.Entity("Common.Infrastructure.Idempotency.IdempotencyMarker"', snapshot)
        # The last block closes the model with no blank line before the pragma, as EF writes it.
        self.assertIn("                });\n#pragma warning restore 612, 618\n", snapshot)

    def test_the_migration_ids_keep_the_template_s_order(self):
        names = sorted(PurePosixPath(p).name for p in self.rendered.created
                       if p.startswith(self.prefix) and not p.endswith(("Designer.cs", "Snapshot.cs")))
        self.assertEqual(
            [
                f"{MIGRATION_ID}_InitialCreate.cs",
                f"{INBOX_MIGRATION_ID}_AddInbox.cs",
                "20260809120400_AddIdempotencyMarkers.cs",
                "20260809120500_IdempotencyMarkerCommittedAtDefault.cs",
                "20260809120600_AddIdempotencyMarkerRowVersion.cs",
                "20260809121000_DropInboxHandledAtIndex.cs"],
            names)

    def test_both_images_restore_a_closure_with_no_domain_project(self):
        for image in (new_service.WORKER_HOST, "Migrator"):
            dockerfile = self.created(f"src/Services/{PROBE}/{PROBE}.{image}/Dockerfile")
            self.assertNotIn(f"{PROBE}.Domain", dockerfile, image)

    def test_the_solution_folder_holds_four_projects_and_three_test_entries(self):
        solution = self.rendered.updated["Platform.slnx"]
        self.assertEqual(4, solution.count(f'<Project Path="src/Services/{PROBE}/'))
        self.assertEqual(3, solution.count(f'<Project Path="tests/{PROBE}.'))

    def test_the_broker_account_writes_its_own_endpoints_and_no_contract(self):
        import json

        definitions = json.loads(self.rendered.updated["deploy/compose/rabbitmq/definitions.json"])
        permission = next(e for e in definitions["permissions"] if e["user"] == f"{PROBE.lower()}-svc")
        for verb in ("configure", "write"):
            self.assertEqual(f"^({PROBE.lower()}-|MassTransit:)", permission[verb])
        self.assertEqual(
            f"^({PROBE.lower()}-|MassTransit:(ReceiveFault$|"
            f"Fault--{PROBE}\\.Infrastructure\\.Messaging:))",
            permission["read"])

    def test_no_building_block_is_written(self):
        self.assertEqual([], [path for path in self.rendered.updated if path.startswith("src/BuildingBlocks/")])

    def test_the_compose_pair_is_migrator_and_worker_and_publishes_no_port(self):
        unit = self.created(UNIT)
        declared = [line for line in unit.split("\n") if new_service.SERVICE_KEY.fullmatch(line)]
        self.assertEqual(declared, [f"  {PROBE.lower()}-migrator:", f"  {PROBE.lower()}-worker:"])
        self.assertNotIn("ports:", unit)


class EveryGateSeesThePureConsumerRender(unittest.TestCase):
    """Each gate's own selector, over the render with no Domain project and no outbox."""

    @classmethod
    def setUpClass(cls):
        cls.rendered = pure_consumer()
        cls.paths = sorted({**cls.rendered.created, **cls.rendered.updated})

    def test_the_render_is_the_seven_projects_the_suite_is_about(self):
        projects = [p for p in self.rendered.created if p.endswith(".csproj")]
        self.assertEqual(len(projects), 7, projects)

    def test_the_licence_gate_walks_every_rendered_project_file(self):
        gate = gate_module("licence-gate", "licence_gate.py")
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            apply(root, pure_consumer(repo_root=root))
            walked = {path.relative_to(root).as_posix() for path in gate.find_projects(root)}
        for path in (p for p in self.rendered.created if p.endswith(".csproj")):
            self.assertIn(path, walked, f"{path} is outside the licence gate's walk")

    def test_the_secret_scan_s_allow_list_covers_every_rendered_tree(self):
        gate = load_scan_gate(REPO_ROOT)
        covers = new_service.allow_list_trees(REPO_ROOT, gate)
        nested = [p for p in self.paths if "/" in p]
        self.assertTrue(nested)
        for path in nested:
            self.assertTrue(any(gate.covers_path(prefix, path) for prefix in covers), path)

    def test_the_comment_gate_reads_every_rendered_source_file(self):
        gate = comment_gate_module()
        unread = [p for p in self.rendered.created if gate.reader_for(p) is None]
        self.assertTrue(len(unread) < len(self.rendered.created))
        for path in unread:
            self.assertTrue(PurePosixPath(path).name == "Dockerfile" or path.endswith(".json"), path)

    def test_the_coverage_filter_sees_no_assembly_of_a_service_with_no_domain_project(self):
        # §12.9 measures the Domain assemblies, and §4.1 gives this shape none: the
        # filter's silence about it is the render's fact rather than the filter's miss.
        module_path = coverage_filter()
        assemblies = [PurePosixPath(p).stem for p in self.rendered.created if p.endswith(".csproj")]
        self.assertTrue(assemblies)
        self.assertEqual([], [a for a in assemblies if re.search(module_path, a)])

    def test_the_architecture_gates_name_no_domain_and_hold_the_dispatcher_s_premise(self):
        worker = self.rendered.created[f"tests/{PROBE}.{new_service.WORKER_HOST}.Tests/ArchitectureTests.cs"]
        self.assertIn("public void Nothing_in_this_service_raises_a_domain_event()", worker)
        self.assertIn(f"typeof({PROBE}.Application.DependencyInjection).Assembly,", worker)
        application = self.rendered.created[f"tests/{PROBE}.Application.Tests/ArchitectureTests.cs"]
        for body in (worker, application):
            self.assertNotIn("AssemblyMarker", body)
            self.assertNotIn(f"{PROBE}.Domain", body)

    def test_the_pipeline_gate_would_see_both_rendered_dockerfiles(self):
        dockerfiles = [p for p in self.rendered.created if p.endswith("/Dockerfile")]
        self.assertEqual(
            sorted(PurePosixPath(p).parent.name for p in dockerfiles),
            [f"{PROBE}.Migrator", f"{PROBE}.{new_service.WORKER_HOST}"])

    def test_the_observability_gate_owes_it_nothing_and_owes_a_domain_one_a_dispatcher(self):
        # check.py's check 8 over a tree holding a service with a Domain and this render: the
        # selector is the Domain project, so adding one is what makes a dispatcher owed.
        check = importlib.util.spec_from_file_location(
            "observability_check",
            REPO_ROOT / "deploy/observability/check.py")
        gate = importlib.util.module_from_spec(check)
        check.loader.exec_module(gate)
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            apply(root, pure_consumer(repo_root=root))
            apply(root, render(SECOND_PROBE, repo_root=root))
            gate.ROOT, gate.failures = root, []
            gate.check_outbox_metrics_per_service()
            self.assertEqual([], gate.failures)

            domain = root / f"src/Services/{PROBE}/{PROBE}.Domain/{PROBE}.Domain.csproj"
            domain.parent.mkdir(parents=True)
            domain.write_text("<Project />", encoding="utf-8")
            gate.failures = []
            gate.check_outbox_metrics_per_service()
            self.assertTrue(any(f.startswith(f"{PROBE} has a Domain project") for f in gate.failures), gate.failures)

    def test_the_observability_gate_refuses_a_dispatcher_with_no_domain_project(self):
        check = importlib.util.spec_from_file_location(
            "observability_check",
            REPO_ROOT / "deploy/observability/check.py")
        gate = importlib.util.module_from_spec(check)
        check.loader.exec_module(gate)
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            apply(root, pure_consumer(repo_root=root))
            hosted = root / f"src/Services/{PROBE}/{PROBE}.Infrastructure/Planted.cs"
            hosted.write_text("services.AddHostedService<OutboxDispatcher>();", encoding="utf-8")
            gate.ROOT, gate.failures = root, []
            gate.check_outbox_metrics_per_service()
            self.assertTrue(
                any(f.startswith(f"{PROBE} hosts OutboxDispatcher with no Domain project") for f in gate.failures),
                gate.failures)

    def test_the_broker_gate_reads_it_as_publishing_nothing(self):
        check = importlib.util.spec_from_file_location(
            "broker_check",
            REPO_ROOT / "deploy/compose/rabbitmq/check_permissions.py")
        gate = importlib.util.module_from_spec(check)
        check.loader.exec_module(gate)
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            apply(root, pure_consumer(repo_root=root))
            apply(root, render(SECOND_PROBE, repo_root=root))
            gate.SERVICES = root / "src" / "Services"
            self.assertFalse(gate.publishes(PROBE))
            self.assertTrue(gate.publishes(SECOND_PROBE))


class RefusesToRun(unittest.TestCase):
    def test_a_name_that_is_not_pascal_case(self):
        # The last two needed `fullmatch`: Python's `$` matches before a
        # trailing newline, so the anchored pattern accepted one and it went
        # into a directory name, a file name and a C# namespace.
        for name in ("zulu", "Zulu.Api", "order-ing", "", "Zulu\n", "Zulu\nEvil"):
            with self.assertRaises(ScaffoldError):
                render(name=name)

    def test_a_template_grant_whose_subscription_moved(self):
        # The render cuts the template's Inventory grant by its spelling; a respelt one must stop it, not pass through.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            definitions = root / (
                scaffold.template.SHARED if frozen(root) else "deploy/compose/rabbitmq/definitions.json")
            text = definitions.read_text(encoding="utf-8")
            respelt = text.replace("\\\\.Inventory\\\\.V2:|", "\\\\.Inventory\\\\.V3:|", 1)
            self.assertNotEqual(text, respelt, "the case, not the render")
            definitions.write_text(respelt, encoding="utf-8")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("does not hold its subscription", str(raised.exception))
            # A pure consumer renders a grant of its own and never reads the template's.
            pure_consumer(repo_root=root)

    def test_the_template_cannot_be_its_own_copy(self):
        with self.assertRaises(ScaffoldError):
            render(name="Catalog")

    def test_the_template_under_another_casing_is_still_the_template(self):
        # `CATALOG` passes an exact-match check and its lower casing is still
        # `catalog`, so the Compose block it renders keeps the template's own
        # service keys — a duplicate pair, on a case-sensitive checkout where
        # the directory collision does not catch it first.
        for alias in ("CATALOG", "catalog", "CaTaLoG"):
            with self.assertRaises(ScaffoldError):
                render(name=alias)

    def test_a_name_the_templates_own_holds_is_refused(self):
        # The leftover check masks the new name first, so `Log` would hide every `Catalog` the rename missed.
        for name in ("Cat", "Log", "Catalo"):
            with self.subTest(name), self.assertRaisesRegex(ScaffoldError, "part of the template's name"):
                render(name=name)

    def test_a_rename_never_re_enters_its_own_output(self):
        # Chained replaces fed each pass to the next: `CATALOGSearch` turned a
        # source `Catalog` into `CATALOGSEARCHSearch`, because the pascal pass
        # produced text the upper pass then matched.
        self.assertEqual("CATALOGSearch.Domain", Names("CATALOGSearch").rename("Catalog.Domain"))
        self.assertEqual("catalogsearch-api", Names("CATALOGSearch").rename("catalog-api"))

        rendered = render(name="CATALOGSearch")
        self.assertIn("src/Services/CATALOGSearch/CATALOGSearch.Domain/AssemblyMarker.cs", rendered.created)

    def test_a_template_unit_whose_start_order_moved(self):
        # Copied as it stands, the template's wait on its seed's consumers
        # would hold every rendered service behind hosts it shares no data with.
        moved = scaffold.render.TEMPLATE_START_ORDER.replace("web-bff", "web-bff-moved")
        with mock.patch.object(scaffold.render, "TEMPLATE_START_ORDER", moved):
            with self.assertRaises(ScaffoldError) as raised:
                render()
        self.assertIn("catalog.yml", str(raised.exception))

    def test_the_compose_header_is_one_line_naming_the_service(self):
        # The line the README's listing command prints for this unit.
        lines = render().created[UNIT].replace("\r\n", "\n").split("\n")
        self.assertTrue(lines[0].startswith(f"# {PROBE}: "), lines[0])
        self.assertEqual("services:", lines[1])

    def test_a_name_longer_than_a_sql_server_identifier(self):
        # The name is the database and the schema, and `sysname` is
        # nvarchar(128). Past that everything renders and the first migration
        # is what fails — late, against a real database.
        self.assertIsNotNone(render(name="A" + "b" * 127))
        with self.assertRaises(ScaffoldError) as raised:
            render(name="A" + "b" * 128)
        self.assertIn("128", str(raised.exception))

    def test_a_name_sql_server_reserves_for_itself(self):
        # The name becomes `Database=<name>`, so `Master` points the migrator
        # at a system database rather than an isolated one, and `Sys` collides
        # with the reserved schema. Both pass every other check and fail — if
        # at all — against a live server.
        for name in ("Master", "Model", "Msdb", "Tempdb", "Sys", "MASTER"):
            with self.assertRaises(ScaffoldError) as raised:
                render(name=name)
            self.assertIn("system name", str(raised.exception), name)

    def test_a_service_named_product_cannot_mask_the_slice_check(self):
        # The mask that lets `CatalogSearch` through would, for a service
        # called `Product`, strip every genuine slice leftover along with the
        # service's own name — and the render would report itself
        # domain-neutral. The slice half therefore runs before the rename,
        # where a `Product` means only itself.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            program = held(root, "src/Services/Catalog/Catalog.Api/Program.cs")
            text = program.read_bytes().decode("utf-8")
            program.write_bytes((text + "// leftover: ProductEndpoints\n").encode("utf-8"))

            with self.assertRaises(ScaffoldError) as raised:
                plan(root, "Product", 5199, MIGRATION_ID)
            self.assertIn("the slice survived", str(raised.exception))

    def test_a_slice_leftover_in_any_casing(self):
        # The template guard has always been case-insensitive; the slice
        # guard was not, so `PRODUCT_ENDPOINT` cleared a check that rejects
        # `ProductEndpoint`. Two halves of one invariant held to one standard.
        for leftover in ("ProductEndpoints", "PRODUCT_ENDPOINT", "product_id"):
            with tempfile.TemporaryDirectory() as directory:
                root = template_copy(Path(directory))
                program = held(root, "src/Services/Catalog/Catalog.Api/Program.cs")
                text = program.read_bytes().decode("utf-8")
                program.write_bytes((text + f"// leftover: {leftover}\n").encode("utf-8"))

                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root)
                self.assertIn("the slice survived", str(raised.exception), leftover)

    def test_a_name_windows_reserves_as_a_device(self):
        # These clear PascalCase, the template check and every collision test,
        # and then `apply()` cannot create `src/Services/Con` or
        # `Con.Domain.csproj` on Windows — a failure in the middle of the
        # write, which is the one place this script promises not to fail.
        for name in ("Con", "Prn", "Aux", "Nul", "Com1", "Lpt9", "CON"):
            with self.assertRaises(ScaffoldError) as raised:
                render(name=name)
            self.assertIn("reserved device name", str(raised.exception), name)

    def test_a_name_whose_projects_would_collide_with_the_building_blocks(self):
        # `Common` renders Common.Domain and Common.Application beside the
        # building blocks of exactly those names — two projects, one assembly
        # identity, a solution that does not build. It was refused before this
        # check too, but only because tests/Common.Domain.Tests happens to
        # exist: an accident, with a message about the wrong thing.
        with self.assertRaises(ScaffoldError) as raised:
            render(name="Common")
        self.assertIn("assembly identity", str(raised.exception))

    def test_a_name_section_4_1_gives_a_worker_is_refused_as_an_api(self):
        # An API render under this name would contradict §4.1. Notifications
        # is outside the loop because the narrower refusal answers it first.
        for name in ("Shipping", "SHIPPING"):
            with self.assertRaises(ScaffoldError) as raised:
                render(name=name)
            self.assertIn("--worker", str(raised.exception))

    def test_the_service_with_no_domain_project_is_refused_outside_the_pure_consumer_mode(self):
        # §4.1 gives Notifications no Domain project, so it renders under
        # --pure-consumer or not at all, and the message names the flag.
        for call in (lambda: render(name="Notifications", port=5198), lambda: worker(name="Notifications")):
            with self.assertRaises(ScaffoldError) as raised:
                call()
            self.assertIn("--pure-consumer", str(raised.exception))

    def test_a_pure_consumer_is_a_worker(self):
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, PROBE, PORT, MIGRATION_ID, pure_consumer=True)
        self.assertIn("implies --worker", str(raised.exception))

    def test_a_pure_consumer_render_refuses_a_port(self):
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, PROBE, PORT, MIGRATION_ID, host=new_service.WORKER_HOST, pure_consumer=True)
        self.assertIn("publishes no port", str(raised.exception))

    def test_an_omission_the_manifest_does_not_hold_refuses_the_run(self):
        stray = scaffold.render.PURE_CONSUMER_OMITTED | {"src/Services/Catalog/Catalog.Api/Nothing.cs"}
        with mock.patch.object(scaffold.render, "PURE_CONSUMER_OMITTED", stray):
            with self.assertRaises(ScaffoldError) as raised:
                pure_consumer()
        self.assertIn("PURE_CONSUMER_OMITTED names files COPIED does not", str(raised.exception))

    def test_a_pure_consumer_table_naming_an_omitted_file_refuses_the_run(self):
        omitted = "src/Services/Catalog/Catalog.Application/Integration/CatalogIntegrationEventMapper.cs"
        with mock.patch.dict(scaffold.patch.PURE_CONSUMER_PATCHES, {omitted: (("x", "y"),)}):
            with self.assertRaises(ScaffoldError) as raised:
                pure_consumer()
        self.assertIn("a pure-consumer table names files the mode omits", str(raised.exception))

    def test_a_span_whose_anchor_has_moved_refuses_the_run(self):
        factory = "tests/Catalog.TestSupport/CatalogApiFactory.cs"
        spans = (("// an anchor the template does not hold", "}\n", ""),)
        with mock.patch.dict(scaffold.patch.PURE_CONSUMER_SPANS, {factory: spans}):
            with self.assertRaises(ScaffoldError) as raised:
                pure_consumer()
        self.assertIn(factory, str(raised.exception))

    def test_a_span_whose_last_anchor_comes_first_is_refused(self):
        with self.assertRaises(ScaffoldError) as raised:
            scaffold.render.replace_span("b a", "a", "b", "", "probe")
        self.assertIn("does not follow its first", str(raised.exception))

    def test_a_name_refusal_answers_before_the_port_one(self):
        # The name decides the host, so it is answered first: asking a caller
        # for a port the next message tells them to drop is a loop.
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, "Shipping", None, MIGRATION_ID)
        self.assertIn("--worker", str(raised.exception))
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, "Notifications", None, MIGRATION_ID)
        self.assertIn("--pure-consumer", str(raised.exception))

    def test_a_worker_render_refuses_a_port(self):
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, PROBE, PORT, MIGRATION_ID, host=new_service.WORKER_HOST)
        self.assertIn("publishes no port", str(raised.exception))

    def test_an_api_render_still_requires_one(self):
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, PROBE, None, MIGRATION_ID)
        self.assertIn("--port", str(raised.exception))

    def test_a_host_this_script_does_not_render(self):
        with self.assertRaises(ScaffoldError) as raised:
            plan(REPO_ROOT, PROBE, None, MIGRATION_ID, host="Daemon")
        self.assertIn("Daemon", str(raised.exception))

    def test_a_name_that_contains_a_template_token_is_still_a_name(self):
        # The straggler check searches for `catalog` and `roduct`, and a
        # service legitimately called CatalogSearch or ProductReviews puts
        # those in every path it generates. Masking the requested name first
        # is what separates "the rename did not reach this" from "the caller
        # asked for it".
        for name in ("CatalogSearch", "ProductReviews"):
            rendered = render(name=name)
            self.assertIn(f"src/Services/{name}/{name}.Domain/AssemblyMarker.cs", rendered.created, name)

    def test_a_service_that_already_exists(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            (root / "src/Services/Zulu").mkdir(parents=True)
            with self.assertRaises(ScaffoldError):
                render(repo_root=root)

    def test_a_port_another_service_already_publishes(self):
        with self.assertRaises(ScaffoldError):
            render(port=5200)

    def test_a_compose_unit_that_already_exists(self):
        # `apply` opens every created path with `w`, and the unit is the one
        # created path outside COPY_ROOTS — so the collision guard that refuses
        # an existing service tree cannot see it. A unit left by a partial run,
        # or written by hand, would be truncated in silence by a script whose
        # contract is that it creates and never merges.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            unit = root / UNIT
            unit.write_text("services:\n  hand-written:\n", encoding="utf-8")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn(UNIT, str(raised.exception))

            # And nothing was written over it: `plan` refuses before `apply`.
            self.assertEqual("services:\n  hand-written:\n", unit.read_text(encoding="utf-8"))

    def test_an_include_line_the_scaffold_cannot_read_stops_it_rather_than_hiding_a_unit(self):
        # A unit whose include line was dropped silently is invisible to the port check and to the guard against
        # including it twice, so the render succeeds with two units on one host port.
        plain = "  - services/web-bff.yml"
        for case, line in (
            ("a trailing comment", plain + "  # the BFF's unit"),
            ("trailing whitespace", plain + " "),
            ("the long form", "  - path: services/web-bff.yml"),
            ("a quoted path", '  - "services/web-bff.yml"'),
        ):
            with self.subTest(case), tempfile.TemporaryDirectory() as directory:
                root = template_copy(Path(directory))
                index = root / COMPOSE_INDEX
                text = index.read_bytes().decode("utf-8")
                self.assertIn(plain, text, "the substitution would miss")
                index.write_bytes(text.replace(plain, line, 1).encode("utf-8"))

                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root, port=5200)
                self.assertIn(COMPOSE_INDEX, str(raised.exception))
                self.assertIn("is not an entry", str(raised.exception))

    def test_a_comment_at_the_left_margin_or_beside_the_key_leaves_every_unit_visible(self):
        # Both are legal YAML, and Compose still includes every entry after them, so the port check must still see
        # the BFF's unit: it refuses its port rather than rendering past it.
        plain = "  - services/web-bff.yml"
        for case, old, new in (
            ("a comment at column 0", plain, "# the BFF's unit\n" + plain),
            ("a comment beside the key", "\ninclude:\n", "\ninclude:  # the units\n"),
        ):
            with self.subTest(case), tempfile.TemporaryDirectory() as directory:
                root = template_copy(Path(directory))
                index = root / COMPOSE_INDEX
                text = index.read_bytes().decode("utf-8").replace("\r\n", "\n")
                self.assertIn(old, text, "the substitution would miss")
                index.write_bytes(text.replace(old, new, 1).encode("utf-8"))

                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root, port=5200)
                self.assertIn("port 5200 is already published", str(raised.exception))

    def test_a_port_an_optional_compose_file_publishes_is_taken(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            optional = root / "deploy/compose/docker-compose.planted.yml"
            optional.write_text('services:\n  planted:\n    ports: [ "127.0.0.1:5196:8080" ]\n', encoding="utf-8")
            with self.assertRaisesRegex(
                ScaffoldError,
                f"port 5196 is already published in {re.escape('deploy/compose/docker-compose.planted.yml')}"
            ):
                render(repo_root=root, port=5196)

    def test_the_templates_env_block_ends_at_any_services_marker(self):
        # Ordering's block removed, the BFF's follows Catalog's, and "The BFF" is no service name.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            example = root / "deploy/compose/.env.example"
            text = example.read_bytes().decode("utf-8").replace("\r\n", "\n")
            stop = text.index("# The BFF's two §7.1 keys")
            if (start := text.find("# Ordering's two §7.1 keys")) >= 0:
                example.write_bytes((text[:start] + text[stop:]).encode("utf-8"))

            env = render(repo_root=root).updated["deploy/compose/.env.example"]

        self.assertEqual(1, env.count("# The BFF's two §7.1 keys"))

    def test_a_template_whose_api_block_is_not_bound_to_loopback(self):
        # The other half of the loopback rule, which a render-and-read
        # assertion cannot reach: the prefix is required of the template, so
        # removing §14.1's bind from Catalog stops the scaffold. Bytes rather
        # than text, because the copy's line endings are the platform's and
        # this substitution must not change them.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            compose = held(root, TEMPLATE_UNIT)
            unbound = compose.read_bytes().replace(b'ports: [ "127.0.0.1:5102:8080" ]', b'ports: [ "5102:8080" ]')
            self.assertIn(b'ports: [ "5102:8080" ]', unbound, "the substitution missed")
            compose.write_bytes(unbound)

            with self.assertRaises(ScaffoldError):
                render(repo_root=root)

    def test_a_name_that_collides_with_an_infrastructure_connection_key(self):
        # §7.1's runtime key is ConnectionStrings__<Service> and the rename
        # writes it, while §14.1's api block already declares
        # ConnectionStrings__RabbitMq, __RedisCache and __RedisCoordination.
        # A service named after one renders the same mapping key twice, with
        # the rename and the straggler check passing and the YAML valid.
        for name in ("RabbitMq", "RedisCache", "RedisCoordination"):
            with self.assertRaises(ScaffoldError) as raised:
                render(name=name)
            self.assertIn(f"ConnectionStrings__{name}", str(raised.exception), name)

    def test_a_name_that_collides_with_an_infrastructure_connection_key_in_another_casing(self):
        # The same defect through a spelling the first check did not cover:
        # these render two YAML keys that .NET's configuration reads as one,
        # and §14.2 makes it case-insensitive, so the refusal compares
        # casefolded. `NAME` admits them all, as `^[A-Z][A-Za-z0-9]*$` says
        # nothing of later capitals; `RabbitMQ` is the product's own spelling.
        for name, declared in (
            ("Rabbitmq", "ConnectionStrings__RabbitMq"),
            ("RABBITMQ", "ConnectionStrings__RabbitMq"),
            ("RabbitMQ", "ConnectionStrings__RabbitMq"),
            ("Rediscache", "ConnectionStrings__RedisCache"),
            ("REDISCACHE", "ConnectionStrings__RedisCache"),
            ("Rediscoordination", "ConnectionStrings__RedisCoordination"),
            ("REDISCOORDINATION", "ConnectionStrings__RedisCoordination"),
        ):
            with self.assertRaises(ScaffoldError) as raised:
                render(name=name)
            message = str(raised.exception)
            # BOTH spellings, because a message naming only one of them reads
            # as wrong to the person who typed the other and cannot find it in
            # the file — and the case-insensitivity is the whole reason this is
            # a collision at all, so a message that omits it is a refusal the
            # reader has no way to check.
            self.assertIn(f"ConnectionStrings__{name}", message, name)
            self.assertIn(declared, message, name)
            self.assertIn("case-insensitive", message, name)

    def test_the_duplicate_key_check_is_looking_at_the_environment_mappings(self):
        # The subject test for the refusal above: it asserts what
        # environment_keys extracted, not what the caller concluded from it,
        # because a pattern that stops matching the template's shape hands the
        # check nothing and every name passes. The whole unit is the block, as
        # §14.1's pair rule leaves a migrator and an api; the count is first.
        block = render().created[UNIT].replace("\r\n", "\n")
        starts = [
            line for line in block.split("\n") if new_service.SERVICE_KEY.fullmatch(line)
        ]
        self.assertEqual([f"  {PROBE.lower()}-migrator:", f"  {PROBE.lower()}-api:"], starts, block)

        mappings = environment_keys(block)

        # Two, one per service, and each with something in it. Flattening them
        # would be weaker as well as wrong — a key in both is two containers
        # agreeing about a variable, not one saying a thing twice.
        self.assertEqual(2, len(mappings), block)
        for mapping in mappings:
            self.assertTrue(mapping, block)

        keys = [key for mapping in mappings for key in mapping]
        # Both halves of the collision, read out of the rendered block itself:
        # the key the rename writes from the service's name, and one §14.1
        # wrote long before it. Lose either and the check above is watching a
        # surface the defect is not on.
        self.assertIn(f"ConnectionStrings__{PROBE}", keys, block)
        self.assertIn("ConnectionStrings__RabbitMq", keys, block)

    def test_a_port_docker_cannot_publish(self):
        # Collision was the only check once, so -1 and 70000 planned happily
        # and were written into Compose.
        for port in (-1, 0, 70000):
            with self.assertRaises(ScaffoldError):
                render(port=port)

    def test_a_migration_id_that_is_not_a_timestamp(self):
        # It reaches a file path, so `..` in it writes outside the service
        # tree — from the flag whose only purpose is repeatable tests.
        for migration_id in (
            "../../../etc/passwd",
            "InitialCreate",
            "2026080912000",
            "20260809120000\n",   # `$` accepts a trailing newline; `fullmatch` does not
        ):
            with self.assertRaises(ScaffoldError):
                plan(REPO_ROOT, "Zulu", PORT, migration_id)

    def test_a_directory_that_is_not_the_repository(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(ScaffoldError):
                render(repo_root=Path(directory))

    def test_a_file_in_the_migrations_directory_nobody_classified(self):
        # A helper or a README beside the migrations stops the run, rather than
        # being dropped in silence: the scaffold does not guess.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            stray = held(root, f"{MIGRATIONS_DIR}/README.md")
            stray.write_bytes(b"# how these migrations were written\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("will not guess", str(raised.exception))

    def test_a_copied_template_file_that_no_longer_exists(self):
        # The mirror of the check below, and the half that was missing. A file
        # added to Catalog stopped the run; a file deleted from it did not —
        # the loop never saw it, its patches never ran, and the scaffold
        # succeeded with a service missing a piece.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            policy = "src/Services/Catalog/Catalog.Infrastructure/Messaging/RetryPolicy.cs"
            held(root, policy).unlink()

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("no longer has", str(raised.exception))
            self.assertIn("RetryPolicy.cs", str(raised.exception))

    def test_a_template_file_nobody_classified(self):
        # The hole the straggler check cannot see: a new Catalog folder carries
        # none of the tokens it searches for, so the classification is what
        # forces the decision.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            unclassified = held(root, "src/Services/Catalog/Catalog.Domain/Wishlists/Wishlist.cs")
            unclassified.parent.mkdir(parents=True)
            unclassified.write_bytes(b"namespace Catalog.Domain.Wishlists;\r\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("not classified", str(raised.exception))

    def test_either_half_of_the_infra_only_pair_going_missing(self):
        # The anchor is the contiguous pair, so a change to either half is
        # caught. Both directions. Catalog's removal takes the pair, and the render then reads none.
        if frozen(REPO_ROOT):
            self.skipTest("the override holds no pair of the template's")
        halves = (
            '  catalog-migrator:\n    profiles: [ "excluded" ]\n',
            '  catalog-api:\n    profiles: [ "excluded" ]\n',
        )
        for half in halves:
            with tempfile.TemporaryDirectory() as directory:
                root = template_copy(Path(directory))
                override = root / "deploy/compose/docker-compose.infra-only.yml"
                text = override.read_bytes().decode("utf-8")
                override.write_bytes(
                    text.replace(half.replace("\n", "\r\n"), "").replace(half, "").encode("utf-8")
                )

                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root)
                self.assertIn("infra-only override", str(raised.exception))

    def test_a_patch_anchor_the_template_no_longer_carries(self):
        # The fragility this design accepts, failing loudly rather than
        # silently producing a service that still names Catalog's slice.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            program = held(root, "src/Services/Catalog/Catalog.Api/Program.cs")
            program.write_bytes(
                program.read_bytes().replace(b"using Catalog.Api.Endpoints;", b"")
            )

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("Program.cs", str(raised.exception))

    def test_a_migration_shape_added_without_the_name_it_is_reported_by(self):
        # `TEMPLATE_MIGRATIONS` and `MIGRATION_LABELS` are paired positionally.
        # `main` catches `ScaffoldError` and nothing else, so a tuple grown
        # without its label must raise that, not a `ValueError` traceback.
        original = new_service.MIGRATION_LABELS
        new_service.MIGRATION_LABELS = original[:-1]
        self.addCleanup(setattr, new_service, "MIGRATION_LABELS", original)

        with self.assertRaises(ScaffoldError) as raised:
            render()
        self.assertIn("MIGRATION_LABELS", str(raised.exception))

    def test_a_credential_shaped_literal_in_the_template_nobody_explained(self):
        # The same refusal as an unclassified file, one gate along, and the
        # safety property the README sells. `SCAN_REASONS` gives one sentence
        # per finding §15.1's scanner reports over a render; a finding no row
        # explains has to stop the run, since the alternative is this script
        # inventing a suppression nobody wrote.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            smoke = held(root, "tests/Catalog.Api.Tests/HostSmokeTests.cs")
            # A shape the scanner recognises, in a file the render copies, under
            # a rule no row in SCAN_REASONS pairs with that path; the value is
            # invented. Assembled from two pieces, because the scanner walks
            # this file too: one source line would be a finding here. The rules
            # are line-based, so the join at run time carries the shape whole.
            shape = b'// const string ApiKey = "' + b'not-a-real-value-either";'
            smoke.write_bytes(smoke.read_bytes() + b"\r\n" + shape + b"\r\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("SCAN_REASONS", str(raised.exception))

    def test_a_second_credential_under_a_rule_the_same_file_already_carries(self):
        # The case the test above does not reach: the rule and the path both
        # already have a row and only the credential is new. With a marker of
        # `""` that row matched the new line too, handing it a sentence about
        # the fixture next to it, a suppression for a credential nobody
        # explained. Assembled from two pieces for the neighbour's reason.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            smoke = held(root, "tests/Catalog.Api.Tests/HostSmokeTests.cs")
            shape = (b'// var other = "Server=x;User Id=sa;Password'
                     + b'=a-different-unusable-value;";')
            smoke.write_bytes(smoke.read_bytes() + b"\r\n" + shape + b"\r\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("SCAN_REASONS", str(raised.exception))

    def test_a_row_whose_marker_explains_every_line_of_its_file(self):
        # The guard over the table itself, rather than over what the template
        # holds. An empty marker is `in` every line, so the row stops naming a
        # literal and accepts its rule blanket across that file — and it reads
        # as deliberate until the second finding arrives to be swallowed, which
        # is why the emptiness is refused rather than the collision waited for.
        original = new_service.SCAN_REASONS
        path, rule, _, reason = original[0]
        new_service.SCAN_REASONS = ((path, rule, "", reason),) + original[1:]
        self.addCleanup(setattr, new_service, "SCAN_REASONS", original)

        with self.assertRaises(ScaffoldError) as raised:
            render()
        self.assertIn("empty marker", str(raised.exception))

    def test_a_row_whose_marker_is_loose_without_being_empty(self):
        # The other half, which a non-empty marker does not buy. `"` is in both
        # password lines of the smoke fixture's file, so this row would explain
        # two findings under one sentence, as wrong as `""`. The check reads
        # what the table selected rather than how it was spelled.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            smoke = held(root, "tests/Catalog.Api.Tests/HostSmokeTests.cs")
            shape = (b'// var other = "Server=x;User Id=sa;Password'
                     + b'=a-different-unusable-value;";')
            smoke.write_bytes(smoke.read_bytes() + b"\r\n" + shape + b"\r\n")

            original = new_service.SCAN_REASONS
            path, rule, _, reason = original[0]
            new_service.SCAN_REASONS = ((path, rule, "Password=", reason),) + original[1:]
            self.addCleanup(setattr, new_service, "SCAN_REASONS", original)

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("different fingerprints", str(raised.exception))

    def test_a_gate_in_the_target_that_is_not_the_one_this_script_shipped_with(self):
        # `load_scan_gate` executes this file, and `--repo-root` chooses the
        # tree it comes out of, so rendering into an unreviewed checkout would
        # run that checkout's Python. A target whose gate differs from the
        # shipped copy is refused, as its scanner verifies the fingerprints.
        # The marker below is inert, so reaching execution proves nothing.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            gate = root / SCAN_GATE
            gate.write_bytes(gate.read_bytes() + b"\nSCAFFOLD_TRUST_PROBE = 1\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("shipped", str(raised.exception))

    def test_bytecode_beside_the_target_s_gate_is_not_run_in_place_of_it(self):
        # An unchecked-hash pyc is never compared with its source, so the gate
        # passing the byte check must still be what runs.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            impostor = Path(directory) / "impostor.py"
            impostor.write_text("RULES = []\n", encoding="utf-8")
            py_compile.compile(
                str(impostor),
                cfile=importlib.util.cache_from_source(str(root / SCAN_GATE)),
                invalidation_mode=py_compile.PycInvalidationMode.UNCHECKED_HASH)

            self.assertTrue(hasattr(load_scan_gate(root, REPO_ROOT), "scan_text"))

    def test_an_allow_list_that_does_not_parse(self):
        # This script appends to that file, so it reads it first — and a file
        # the gate already rejects is not one to append to: the run would
        # produce a tree whose scan fails on a line the render did not write,
        # reported against the branch that rendered.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            allow_list = next((root / SCAN_ALLOW_LIST).glob("*.txt"))
            allow_list.write_bytes(
                allow_list.read_bytes() + b"this line has no pipes at all\n")

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn(SCAN_ALLOW_LIST, str(raised.exception))

    def test_a_github_directory_carrying_neither_the_gate_nor_the_list(self):
        # `.github/` absent is the degradation and is tested next door. A
        # checkout that has the directory and is missing a piece of the gate is
        # a real tree, and rendering a service the scanner refuses, without
        # saying so, is not tolerated; the other shared files raise inside
        # `read`.
        for missing in (SCAN_GATE, SCAN_ALLOW_LIST):
            with tempfile.TemporaryDirectory() as directory:
                root = template_copy_with_gate(Path(directory))
                target = root / missing
                if target.is_dir():
                    shutil.rmtree(target)
                else:
                    target.unlink()

                with self.assertRaises(ScaffoldError) as raised:
                    render(repo_root=root)
                self.assertIn(missing, str(raised.exception), missing)

    def test_a_gate_that_is_not_a_python_module(self):
        # The gate's source is executed as it is, so a malformed one must
        # leave as a ScaffoldError, past which `main` prints one stderr line.
        # TOOL_ROOT is pointed at the same root, so the trust check next door
        # passes and this one answers; otherwise the two refusals race, and
        # the gate here is malformed and differs from the shipped copy.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            (root / SCAN_GATE).write_bytes(b"def (\n")
            self.addCleanup(setattr, new_service, "TOOL_ROOT", new_service.TOOL_ROOT)
            new_service.TOOL_ROOT = root

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("did not load", str(raised.exception))

    def test_a_gate_that_loads_and_is_not_the_secret_scan(self):
        # A module that imports is not a module that is the gate. Without this
        # the failure is an AttributeError three frames later, naming a symbol
        # rather than the file the caller pointed at. TOOL_ROOT is pointed at
        # the same root as above: this asserts the member check, which only
        # runs on a gate the trust check has admitted.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))
            (root / SCAN_GATE).write_bytes(b"RULES = []\n")
            self.addCleanup(setattr, new_service, "TOOL_ROOT", new_service.TOOL_ROOT)
            new_service.TOOL_ROOT = root

            with self.assertRaises(ScaffoldError) as raised:
                render(repo_root=root)
            self.assertIn("read_allowed", str(raised.exception))

    def test_a_name_that_is_a_prefix_of_the_broker_connection_key(self):
        # Not a refusal. The Compose rows are keyed on the value, not on
        # `ConnectionStrings__Catalog`, which renames to
        # `ConnectionStrings__<Name>`, a substring of the broker line's
        # `ConnectionStrings__RabbitMq` for every name that is a prefix of
        # `RabbitMq`; no service name reaches a marker taken from the value.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy_with_gate(Path(directory))

            rendered = plan(root, "Rabbit", PORT, MIGRATION_ID)

            gate = load_scan_gate(root)
            entries, problems = [], []
            for body in allow_list_appended(rendered).values():
                found, said = allow_list_entries(gate, body)
                entries.extend(found)
                problems.extend(said)
            self.assertEqual([], problems)
            reasons = [
                entry.reason for entry in entries
                if entry.path.startswith("deploy/compose/services/")
            ]
            self.assertIn("Rabbit's local connection default, in-cluster hostname.", reasons)
            self.assertIn(
                "Section 14.1's broker default for Rabbit, the per-service account "
                "that replaced guest.",
                reasons,
            )

    def test_nothing_is_written_when_the_run_refuses(self):
        # A *refused* run writes nothing, because the whole render is a value
        # until `apply` is called. That is the guarantee, and it is narrower
        # than "no half-scaffolded state": `apply` writes in a loop and an I/O
        # failure partway does leave a partial tree — see its docstring.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            before = sorted(path.relative_to(root).as_posix() for path in root.rglob("*"))

            with self.assertRaises(ScaffoldError):
                plan(root, "Zulu", 5200, MIGRATION_ID)

            after = sorted(path.relative_to(root).as_posix() for path in root.rglob("*"))
            self.assertEqual(before, after)


class Applies(unittest.TestCase):
    def test_it_writes_every_planned_file_and_nothing_else(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))
            rendered = plan(root, "Zulu", PORT, MIGRATION_ID)

            apply(root, rendered)

            # Both maps, not just `created`. Read back only the new files, this
            # asserted the half of `apply()` that is least likely to break: a
            # regression that omitted or corrupted every shared-file update
            # would have passed a test whose name says "every planned file".
            for relative, text in {**rendered.created, **rendered.updated}.items():
                # utf-8, not utf-8-sig: the byte-order mark is content here,
                # and a reader that swallowed it could not tell the machine-
                # owned migration files from the hand-written ones.
                self.assertEqual(text, (root / relative).read_bytes().decode("utf-8"))
            self.assertFalse((root / "src/Services/Zulu/Zulu.Domain/Products").exists())


class RunsMain(unittest.TestCase):
    """`main` in this process, and what it wrote; it holds no test of its own."""

    def run_main(self, *argv: str) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = main(list(argv))
        return code, out.getvalue(), err.getvalue()


class TheCommandLine(RunsMain):
    """`main` itself, which the tests above go around.

    Argument parsing, the default migration id, the exit codes and the
    stdout and stderr; the licence gate tests its own `main` the same way.
    """

    def test_a_successful_run_reports_what_it_wrote_and_exits_zero(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            code, out, err = self.run_main(
                "Zulu",
                "--port",
                str(PORT),
                "--repo-root",
                str(root),
                "--migration-id",
                MIGRATION_ID,
            )

            self.assertEqual(0, code)
            self.assertEqual("", err)
            # A count and not a list: a number a test pins fails when it is
            # wrong. This root has no `.github/`, so §15.1's allow-list step
            # degrades and writes no file.
            self.assertIn("88 files created, 7 updated", out)
            self.assertIn(f"port {PORT}", out)
            self.assertTrue((root / "src/Services/Zulu/Zulu.Api/Program.cs").exists())

    def test_a_refused_run_exits_one_with_the_reason_on_stderr(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            code, out, err = self.run_main("Shipping", "--port", str(PORT), "--repo-root", str(root))

            self.assertEqual(1, code)
            self.assertEqual("", out, "a refused run must not report success")
            self.assertIn("Worker", err)

    def test_the_port_is_required_for_an_api_render(self):
        # Optional to argparse, because a worker refuses one, and required by
        # `plan` for an API render — so the refusal is the script's one line.
        code, out, err = self.run_main("Zulu", "--migration-id", MIGRATION_ID)
        self.assertEqual(1, code)
        self.assertEqual("", out)
        self.assertIn("--port is required", err)

    def test_a_worker_run_reports_that_it_publishes_no_port(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            code, out, err = self.run_main(
                "Zulu",
                "--worker",
                "--repo-root",
                str(root),
                "--migration-id",
                MIGRATION_ID,
            )

            self.assertEqual(0, code)
            self.assertEqual("", err)
            self.assertIn("updated, publishing no port.", out)
            self.assertTrue((root / "src/Services/Zulu/Zulu.Worker/Program.cs").exists())

    def test_a_pure_consumer_run_reports_its_count_and_that_it_publishes_no_port(self):
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            code, out, err = self.run_main(
                "Zulu",
                "--pure-consumer",
                "--repo-root",
                str(root),
                "--migration-id",
                MIGRATION_ID,
            )

            self.assertEqual(0, code)
            self.assertEqual("", err)
            # No allow-list file here either, for the same reason.
            self.assertIn("65 files created, 7 updated, publishing no port.", out)
            self.assertFalse((root / "src/Services/Zulu/Zulu.Domain").exists())

    def test_fourteen_digits_that_are_not_a_date_refuse_in_one_line(self):
        # MIGRATION_ID checks the shape, which is its job — month thirteen is
        # fourteen digits. next_migration_id is what notices, and strptime's
        # ValueError is not a ScaffoldError, so before this the CLI answered a
        # bad flag with a traceback where every other refusal is one line.
        with tempfile.TemporaryDirectory() as directory:
            root = template_copy(Path(directory))

            code, _, err = self.run_main(
                "Zulu",
                "--port",
                str(PORT),
                "--migration-id",
                "20261301000000",
                "--repo-root",
                str(root),
            )

            self.assertEqual(1, code)
            self.assertNotIn("Traceback", err)
            self.assertIn("20261301000000", err)

    def test_a_migration_added_straight_after_a_render_sorts_last(self):
        # The clock is fixed and its local zone is five hours east, so an id read in local time is another id;
        # on a UTC runner the two would agree and an id in the past alone would pass either.
        instant = datetime(2026, 11, 14, 23, 30, 5, tzinfo=timezone.utc)

        class Clock(datetime):
            @classmethod
            def now(cls, tz=None):
                local = instant.astimezone(timezone(timedelta(hours=5)))
                return instant.astimezone(tz) if tz else local.replace(tzinfo=None)

        with tempfile.TemporaryDirectory() as directory, mock.patch.object(new_service, "datetime", Clock):
            for mode, first, last in (
                (("--port", str(PORT)), "20261114231905", "20261114233005_IncludeProcessedAtInClaimIndex.cs"),
                (("--worker",), "20261114231905", "20261114233005_IncludeProcessedAtInClaimIndex.cs"),
                (("--pure-consumer",), "20261114232005", "20261114233005_DropInboxHandledAtIndex.cs"),
            ):
                with self.subTest(mode=mode[0]):
                    root = template_copy(Path(directory) / mode[0])
                    self.assertEqual(0, self.run_main("Zulu", *mode, "--repo-root", str(root))[0])

                    migrations = root / "src/Services/Zulu/Zulu.Infrastructure/Persistence/Migrations"
                    # The id `dotnet ef migrations add` gives a second later.
                    added = f"{instant + timedelta(seconds=1):%Y%m%d%H%M%S}_AddWidgets.cs"
                    (migrations / added).touch()
                    generated = sorted(
                        p.name for p in migrations.glob("*_*.cs") if not p.name.endswith(".Designer.cs"))
                    self.assertEqual(f"{first}_InitialCreate.cs", generated[0])
                    self.assertEqual([last, added], generated[-2:])



# Shipping's scaffold commit. The check reads history, so CI's scaffold job fetches it whole.
SHIPPING_SCAFFOLD = "1330651c"
# The commit after it, which adds no service.
SHIPPING_FIRST_FEATURE = "68f7f1e8"
OBSERVABILITY_TESTS = "tests/Common.Web.Tests/ObservabilityTests.cs"


def require_history(repo_root: Path, commit: str) -> None:
    """Skip where this copy lacks the commit or its parent, as a shallow clone or an archive does.

    Never in CI, which fetches the history whole: a skip there would switch the check off unseen.
    """
    if os.environ.get("CI"):
        return
    try:
        scaffold.reproduce.git(repo_root, "rev-parse", "--verify", "--quiet", f"{commit}^1^{{commit}}")
    except ScaffoldError:
        raise unittest.SkipTest(
            f"this copy's git history lacks {commit} or its parent, as a shallow clone's or an archive's does") from None


class VerifiesAScaffoldCommit(RunsMain):
    """`--verify`, the proof of README.md's *A scaffold commit is the scaffold's output*."""

    @classmethod
    def setUpClass(cls):
        require_history(REPO_ROOT, SHIPPING_SCAFFOLD)
        cls.scaffolded = scaffold.reproduce.arguments(REPO_ROOT, SHIPPING_SCAFFOLD)
        with tempfile.TemporaryDirectory() as directory:
            cls.rendered = scaffold.reproduce.render(REPO_ROOT, cls.scaffolded, Path(directory))
        cls.found = cls.differences_from(cls.rendered)

    @classmethod
    def differences_from(cls, rendered: dict[str, bytes]) -> dict[str, str]:
        with mock.patch.object(scaffold.reproduce, "render", return_value=rendered):
            return scaffold.reproduce.differences(REPO_ROOT, cls.scaffolded)

    def verify_against(self, lines: list[str]) -> tuple[int, str, str]:
        """The cached render judged against a known-differences file of these lines."""
        with tempfile.TemporaryDirectory() as directory:
            known = Path(directory) / "known-differences.txt"
            known.write_text("".join(f"{line}\n" for line in lines), encoding="utf-8")
            with (
                mock.patch.object(scaffold.reproduce, "KNOWN_DIFFERENCES", known),
                mock.patch.object(scaffold.reproduce, "differences", return_value=self.found)
            ):
                return self.run_main("--verify", SHIPPING_SCAFFOLD)

    def listed(self) -> list[str]:
        text = scaffold.reproduce.KNOWN_DIFFERENCES.read_text(encoding="utf-8")
        return [line for line in text.splitlines() if line.startswith(SHIPPING_SCAFFOLD)]

    def test_the_arguments_are_the_ones_the_commit_rendered_with(self):
        self.assertEqual(["Shipping", "--worker", "--migration-id", "20260927143053"], self.scaffolded.argv)

    def test_the_render_differs_from_the_commit_by_its_hand_edit_alone(self):
        self.assertEqual([OBSERVABILITY_TESTS], sorted(self.found))

    def test_a_rendered_file_the_commit_carries_otherwise_is_a_difference(self):
        edited = {**self.rendered, "Platform.slnx": self.rendered["Platform.slnx"] + b"<!-- -->"}

        self.assertEqual("the commit's content is not the render's", self.differences_from(edited).get("Platform.slnx"))

    def test_a_rendered_file_the_commit_lacks_is_a_difference(self):
        extra = {**self.rendered, "src/Services/Shipping/Extra.cs": b"namespace Shipping;"}

        self.assertEqual(
            "the render writes it and the commit does not carry it",
            self.differences_from(extra).get("src/Services/Shipping/Extra.cs"))

    def test_line_endings_alone_are_not_a_difference(self):
        crlf = {path: content.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
                for path, content in self.rendered.items()}

        self.assertEqual(self.found, self.differences_from(crlf))

    def test_shipping_s_scaffold_commit_passes_with_its_known_differences(self):
        code, out, err = self.run_main("--verify", SHIPPING_SCAFFOLD)

        self.assertEqual(0, code, err)
        self.assertEqual("", err)
        self.assertIn(f"known: {OBSERVABILITY_TESTS}", out)
        self.assertIn("Reproduced", out)

    def test_removing_a_known_difference_fails_naming_its_path(self):
        remaining = [line for line in self.listed() if OBSERVABILITY_TESTS not in line]

        code, out, err = self.verify_against(remaining)

        self.assertEqual(1, code)
        self.assertIn(
            f"{OBSERVABILITY_TESTS}: the commit changes it and the render does not, "
            f"and it is not a known difference",
            err)
        self.assertNotIn("Reproduced", out)

    def test_a_known_difference_listed_for_another_commit_does_not_apply(self):
        code, _, err = self.verify_against(
            [line.replace(SHIPPING_SCAFFOLD, "66eb3258", 1) for line in self.listed()])

        self.assertEqual(1, code)
        self.assertIn(f"{OBSERVABILITY_TESTS}: the commit changes it", err)

    def test_a_known_difference_the_render_reproduces_fails(self):
        code, _, err = self.verify_against(
            [*self.listed(), f"{SHIPPING_SCAFFOLD} Platform.slnx the render writes it exactly"])

        self.assertEqual(1, code)
        self.assertIn("Platform.slnx is a known difference the render reproduces", err)

    def test_a_commit_that_is_not_a_scaffold_fails_in_one_line(self):
        code, out, err = self.run_main("--verify", SHIPPING_FIRST_FEATURE)

        self.assertEqual(1, code)
        self.assertEqual("", out)
        self.assertIn("is not a scaffold commit", err)


class RefusesWhatItCannotVerify(RunsMain):
    """`--verify`'s refusals that need no commit of this repository, so a copy without history runs them."""

    def test_an_unknown_commit_fails_in_one_line(self):
        with tempfile.TemporaryDirectory() as directory:
            scaffold.reproduce.git(Path(directory), "init", "--quiet")

            code, out, err = self.run_main("--verify", "0" * 40, "--repo-root", directory)

        self.assertEqual(1, code)
        self.assertEqual("", out)
        self.assertIn(f"{'0' * 40} names no commit in this checkout", err)

    def test_an_option_is_not_taken_for_a_commit(self):
        code, _, err = self.run_main("--verify=--output=x")

        self.assertEqual(1, code)
        self.assertIn("'--output=x' is not a commit name", err)

    def test_a_commit_outside_head_s_history_or_without_a_parent_is_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def git(*args: str, stdin: bytes | None = None) -> str:
                return scaffold.reproduce.git(root, *args, stdin=stdin).decode("ascii").strip()

            git("init", "--quiet")
            tree = git("hash-object", "-w", "-t", "tree", "--stdin", stdin=b"")
            identity = ("-c", "user.name=scaffold", "-c", "user.email=scaffold@example.invalid")
            head = git(*identity, "commit-tree", tree, "-m", "head")
            elsewhere = git(*identity, "commit-tree", tree, "-m", "elsewhere")
            git("update-ref", "HEAD", head)

            with self.assertRaisesRegex(ScaffoldError, "not in HEAD's history"):
                scaffold.reproduce.arguments(root, elsewhere)
            with self.assertRaisesRegex(ScaffoldError, "has no parent"):
                scaffold.reproduce.arguments(root, head)

    def test_a_name_that_is_no_commit_blames_a_shallow_clone_only_in_one(self):
        """A typo in a full clone is a typo; only a shallow one can lack a commit that exists."""
        with tempfile.TemporaryDirectory() as directory:
            full, shallow = Path(directory) / "full", Path(directory) / "shallow"
            full.mkdir()

            def git(root: Path, *args: str, stdin: bytes | None = None) -> str:
                return scaffold.reproduce.git(root, *args, stdin=stdin).decode("ascii").strip()

            git(full, "init", "--quiet")
            tree = git(full, "hash-object", "-w", "-t", "tree", "--stdin", stdin=b"")
            identity = ("-c", "user.name=scaffold", "-c", "user.email=scaffold@example.invalid")
            first = git(full, *identity, "commit-tree", tree, "-m", "first")
            git(full, "update-ref", "HEAD", git(full, *identity, "commit-tree", tree, "-p", first, "-m", "second"))
            git(full, "clone", "--quiet", "--depth", "1", full.resolve().as_uri(), str(shallow))

            with self.assertRaises(ScaffoldError) as typo:
                scaffold.reproduce.arguments(full, "no-such-name")
            self.assertIn("names no commit in this checkout", str(typo.exception))
            self.assertNotIn("shallow", str(typo.exception))
            with self.assertRaisesRegex(ScaffoldError, "a shallow clone lacks"):
                scaffold.reproduce.arguments(shallow, first)

    def test_verify_takes_no_render_arguments(self):
        with contextlib.redirect_stderr(io.StringIO()) as err, self.assertRaises(SystemExit):
            main(["Shipping", "--verify", SHIPPING_SCAFFOLD])
        self.assertIn("reads the service and its arguments from the commit", err.getvalue())


class SkipsOnlyWithoutHistory(unittest.TestCase):
    """What `VerifiesAScaffoldCommit` does in a copy that lacks its commit."""

    @contextlib.contextmanager
    def copies(self):
        """A directory with no repository, as an unpacked archive is, and a shallow clone, with the clone's source."""
        with tempfile.TemporaryDirectory() as directory:
            archive, full, shallow = (Path(directory) / name for name in ("archive", "full", "shallow"))
            archive.mkdir()
            full.mkdir()

            def git(*args: str, stdin: bytes | None = None) -> str:
                return scaffold.reproduce.git(full, *args, stdin=stdin).decode("ascii").strip()

            git("init", "--quiet")
            tree = git("hash-object", "-w", "-t", "tree", "--stdin", stdin=b"")
            identity = ("-c", "user.name=scaffold", "-c", "user.email=scaffold@example.invalid")
            first = git(*identity, "commit-tree", tree, "-m", "first")
            head = git(*identity, "commit-tree", tree, "-p", first, "-m", "second")
            git("update-ref", "HEAD", head)
            git("clone", "--quiet", "--depth", "1", full.resolve().as_uri(), str(shallow))
            yield {"archive": archive, "shallow": shallow}, full, head

    def set_up(self, root: Path, environment: dict[str, str]) -> None:
        """The class's own set-up, run against another checkout."""
        with (
            mock.patch.dict(os.environ, environment),
            mock.patch.object(sys.modules[__name__], "REPO_ROOT", root)
        ):
            if "CI" not in environment:
                os.environ.pop("CI", None)
            VerifiesAScaffoldCommit.setUpClass()

    def test_a_copy_without_the_commit_skips_naming_the_history(self):
        with self.copies() as (copies, _, _):
            for name, root in copies.items():
                with self.subTest(name), self.assertRaisesRegex(
                    unittest.SkipTest,
                    f"git history lacks {SHIPPING_SCAFFOLD}"
                ):
                    self.set_up(root, {})

    def test_in_ci_a_missing_commit_fails(self):
        with self.copies() as (copies, _, _):
            for name, root in copies.items():
                with self.subTest(name):
                    # Both are caught, because a skip that escaped here would skip this test too and fail nothing.
                    with self.assertRaises((ScaffoldError, unittest.SkipTest)) as refused:
                        self.set_up(root, {"CI": "true"})
                    self.assertIsInstance(refused.exception, ScaffoldError)

    def test_a_commit_is_required_with_its_parent(self):
        """A shallow clone's oldest commit is there and cannot be verified; its source's can."""
        with self.copies() as (copies, full, head), mock.patch.dict(os.environ):
            os.environ.pop("CI", None)

            require_history(full, head)
            with self.assertRaises(unittest.SkipTest):
                require_history(copies["shallow"], head)


class ReadsAScaffoldCommitsShape(unittest.TestCase):
    """`--verify`'s reading of a scaffold commit's shape, and the arguments it renders that shape with."""

    def test_a_pure_consumer_commit_is_rendered_with_its_own_flag(self):
        scaffolded = scaffold.reproduce.Scaffolded("c" * 40, "p" * 40, "Notifications", True, None, MIGRATION_ID, True)
        self.assertEqual(["Notifications", "--pure-consumer", "--migration-id", MIGRATION_ID], scaffolded.argv)

    def test_a_worker_with_no_domain_project_is_read_as_a_pure_consumer(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def git(*args: str, stdin: bytes | None = None) -> str:
                return scaffold.reproduce.git(root, *args, stdin=stdin).decode("ascii").strip()

            identity = ("-c", "user.name=scaffold", "-c", "user.email=scaffold@example.invalid")
            git("init", "--quiet")
            empty = git("hash-object", "-w", "-t", "tree", "--stdin", stdin=b"")
            parent = git(*identity, "commit-tree", empty, "-m", "parent")
            for relative in (
                    f"src/Services/{PROBE}/{PROBE}.Worker/Program.cs",
                    f"src/Services/{PROBE}/{PROBE}.Infrastructure/Persistence/Migrations/"
                    f"{MIGRATION_ID}_InitialCreate.cs"):
                (root / relative).parent.mkdir(parents=True, exist_ok=True)
                (root / relative).write_text("//\n", encoding="utf-8")
            git("add", "--all")
            child = git(*identity, "commit-tree", git("write-tree"), "-p", parent, "-m", "render")
            git("update-ref", "HEAD", child)

            scaffolded = scaffold.reproduce.arguments(root, child)

        self.assertTrue(scaffolded.pure_consumer)
        self.assertEqual([PROBE, "--pure-consumer", "--migration-id", MIGRATION_ID], scaffolded.argv)


# A parent's scaffold that records the environment it was run with and the fact that it ran.
RECORDING_SCAFFOLD = (
    "import os, pathlib, sys\n"
    "root = pathlib.Path(sys.argv[sys.argv.index('--repo-root') + 1])\n"
    "(root / 'seen.txt').write_text(' '.join(sorted(os.environ)), encoding='utf-8')\n"
)


class RunsOnlyAParentScaffoldItCanVouchFor(unittest.TestCase):
    """`--verify` executes the parent's tree, so it holds that tree to `load_scan_gate`'s trust rule."""

    def parent_carrying(self, root: Path, files: dict[str, str | bytes]) -> str:
        def git(*args: str, stdin: bytes | None = None) -> str:
            return scaffold.reproduce.git(root, *args, stdin=stdin).decode("ascii").strip()

        git("init", "--quiet")
        for relative, content in files.items():
            (root / relative).parent.mkdir(parents=True, exist_ok=True)
            data = content.encode("utf-8") if isinstance(content, str) else content
            (root / relative).write_bytes(data)
        git("add", "--all", "--force")
        identity = ("-c", "user.name=scaffold", "-c", "user.email=scaffold@example.invalid")
        parent = git(*identity, "commit-tree", git("write-tree"), "-m", "parent")
        git("update-ref", "HEAD", parent)
        return parent

    def render(self, root: Path, parent: str, tool_root: Path = REPO_ROOT) -> tuple[dict[str, bytes], Path]:
        scaffolded = scaffold.reproduce.Scaffolded("c" * 40, parent, PROBE, True, None, MIGRATION_ID)
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        return scaffold.reproduce.render(root, scaffolded, directory, tool_root), directory

    def shipped_copy(self, directory: Path) -> None:
        source = REPO_ROOT / scaffold.reproduce.SCAFFOLD
        shutil.copytree(source, directory / scaffold.reproduce.SCAFFOLD, ignore=shutil.ignore_patterns("__pycache__"))
        # The kept template is under the scaffold, so it is there already.
        for relative in (SCAN_GATE,) if frozen(REPO_ROOT) else (SCAN_GATE, TEMPLATE_UNIT):
            (directory / relative).parent.mkdir(parents=True)
            shutil.copyfile(REPO_ROOT / relative, directory / relative)
        for root in () if frozen(REPO_ROOT) else COPY_ROOTS:
            shutil.copytree(REPO_ROOT / root, directory / root, ignore=shutil.ignore_patterns("bin", "obj"))

    def test_a_parent_scaffold_that_neither_landed_nor_shipped_is_not_run(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            parent = self.parent_carrying(root, {"tools/new-service/new_service.py": RECORDING_SCAFFOLD})

            with self.assertRaisesRegex(
                ScaffoldError,
                "tools/new-service/new_service.py is not the one this script shipped with"
            ):
                self.render(root, parent)

    def test_the_verified_repository_s_own_origin_main_does_not_vouch_for_its_parent(self):
        # A clone of a fork answers for itself: its origin/main is the fork's, and holds this parent.
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            parent = self.parent_carrying(root, {"tools/new-service/new_service.py": RECORDING_SCAFFOLD})
            scaffold.reproduce.git(root, "update-ref", scaffold.reproduce.LANDED, parent)

            with self.assertRaisesRegex(
                ScaffoldError,
                "tools/new-service/new_service.py is not the one this script shipped with"
            ):
                self.render(root, parent)

    def test_a_parent_landed_on_the_script_s_repository_renders_that_repository_s_tree(self):
        # The replace ref makes the verified repository answer for the landed id with another tree.
        with tempfile.TemporaryDirectory() as first, tempfile.TemporaryDirectory() as second:
            root, tool_root = Path(first), Path(second)
            parent = self.parent_carrying(root, {"tools/new-service/new_service.py": RECORDING_SCAFFOLD})
            scaffold.reproduce.git(tool_root, "init", "--quiet")
            scaffold.reproduce.git(tool_root, "fetch", "--quiet", str(root), parent)
            scaffold.reproduce.git(tool_root, "update-ref", scaffold.reproduce.LANDED, parent)
            replacement = self.parent_carrying(root, {"tools/new-service/new_service.py": "raise SystemExit(1)\n"})
            scaffold.reproduce.git(root, "update-ref", f"refs/replace/{parent}", replacement)

            rendered, _ = self.render(root, parent, tool_root)

        self.assertIn("seen.txt", rendered)

    def test_a_landed_parent_scaffold_runs_without_the_caller_s_environment(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            parent = self.parent_carrying(root, {"tools/new-service/new_service.py": RECORDING_SCAFFOLD})
            scaffold.reproduce.git(root, "update-ref", scaffold.reproduce.LANDED, parent)

            with mock.patch.dict(scaffold.reproduce.os.environ, {"SCAFFOLD_CALLER_ONLY": "1"}):
                rendered, _ = self.render(root, parent, root)

        seen = rendered["seen.txt"].decode("utf-8").split()
        self.assertNotIn("SCAFFOLD_CALLER_ONLY", seen)
        self.assertIn("PYTHONUTF8", seen)

    def test_bytecode_the_parent_carries_is_never_read_in_place_of_its_source(self):
        # An unchecked-hash pyc is run without reading its source, so vouch's comparison never sees it.
        with tempfile.TemporaryDirectory() as directory:
            planted = Path(directory) / "helper.py"
            planted.write_text("MARK = 'pyc'\n", encoding="utf-8")
            compiled = Path(directory) / "helper.pyc"
            py_compile.compile(
                str(planted),
                cfile=str(compiled),
                invalidation_mode=py_compile.PycInvalidationMode.UNCHECKED_HASH)
            cache = f"tools/new-service/__pycache__/helper.{sys.implementation.cache_tag}.pyc"
            root = Path(directory) / "repository"
            root.mkdir()
            parent = self.parent_carrying(
                root,
                {
                    "tools/new-service/new_service.py":
                        RECORDING_SCAFFOLD + "import helper\n(root / 'mark.txt').write_text(helper.MARK)\n",
                    "tools/new-service/helper.py": "MARK = 'source'\n",
                    cache: compiled.read_bytes(),
                })
            scaffold.reproduce.git(root, "update-ref", scaffold.reproduce.LANDED, parent)

            rendered, _ = self.render(root, parent, root)

        self.assertEqual(b"source", rendered["mark.txt"])

    def test_a_parent_carrying_the_shipped_scaffold_is_vouched_for(self):
        with tempfile.TemporaryDirectory() as directory:
            self.shipped_copy(Path(directory))

            scaffold.reproduce.vouch("p" * 40, Path(directory), REPO_ROOT)

    def test_a_file_the_shipped_scaffold_lacks_or_a_changed_gate_is_refused(self):
        for relative, content in (("tools/new-service/re.py", "raise SystemExit"), (SCAN_GATE, "raise SystemExit")):
            with self.subTest(relative), tempfile.TemporaryDirectory() as directory:
                self.shipped_copy(Path(directory))
                (Path(directory) / relative).write_text(content, encoding="utf-8")

                with self.assertRaisesRegex(ScaffoldError, f"its {re.escape(relative)} is not"):
                    scaffold.reproduce.vouch("p" * 40, Path(directory), REPO_ROOT)

    def test_a_template_that_is_not_the_shipped_one_is_refused(self):
        marker, added, unit = (
            held(REPO_ROOT, path).relative_to(REPO_ROOT).as_posix() for path in (
                "src/Services/Catalog/Catalog.Domain/Catalog.Domain.csproj",
                "src/Services/Catalog/Catalog.Domain/Unreviewed.cs",
                TEMPLATE_UNIT))
        for relative, content in ((marker, "changed"), (added, "added"), (marker, None), (unit, "changed")):
            with self.subTest(relative, content=content), tempfile.TemporaryDirectory() as directory:
                self.shipped_copy(Path(directory))
                path = Path(directory) / relative
                if content is None:
                    path.unlink()
                else:
                    path.write_text(content, encoding="utf-8")

                with self.assertRaisesRegex(ScaffoldError, f"its {re.escape(relative)} is not"):
                    scaffold.reproduce.vouch("p" * 40, Path(directory), REPO_ROOT)

    def test_a_link_on_the_way_to_the_scaffold_is_refused_though_every_file_matches(self):
        template = FROZEN if frozen(REPO_ROOT) else "src/Services/Catalog"
        # Patched rather than created: Windows grants a symlink only to an elevated or developer account.
        for linked in ("tools", "tools/new-service/scaffold", ".github/secret-scan", template):
            with self.subTest(linked), tempfile.TemporaryDirectory() as directory:
                self.shipped_copy(Path(directory))
                link = Path(directory) / linked

                with (
                    mock.patch.object(scaffold.reproduce.Path, "is_symlink", lambda path: path == link),
                    self.assertRaisesRegex(ScaffoldError, f"'s {re.escape(linked)} is a link")
                ):
                    scaffold.reproduce.vouch("p" * 40, Path(directory), REPO_ROOT)



if __name__ == "__main__":
    unittest.main()
