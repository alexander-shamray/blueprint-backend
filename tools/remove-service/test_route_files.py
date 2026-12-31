"""What a removed service takes out of the gateway and out of every unit's waits, in a made-up tree (ADR-447).

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import route_files
from new_service import Names, ScaffoldError

UNIT = "deploy/compose/services/zulu.yml"


def route(name: str, cluster: str, policy: str = "authenticated", limiter: str = "authenticated") -> str:
    return (
        f"      // {name}'s own comment.\n"
        f'      "{name}": {{\n'
        f'        "ClusterId": "{cluster}",\n'
        f'        "Match": {{ "Path": "/api/v1/{name}/{{**catch-all}}" }},\n'
        f'        "AuthorizationPolicy": "{policy}",\n'
        f'        "RateLimiterPolicy": "{limiter}"\n'
        "      }")


def cluster(name: str, *hosts: str) -> str:
    dialled = ",\n".join(f'          "d{i}": {{ "Address": "http://{host}:8080/" }}' for i, host in enumerate(hosts))
    return f'      "{name}": {{\n        "Destinations": {{\n{dialled}\n        }}\n      }}'


def route_file(routes: list[str], clusters: list[str]) -> str:
    return (
        '{\n  "ReverseProxy": {\n    // Every route.\n    "Routes": {\n' + ",\n".join(routes)
        + '\n    },\n    "Clusters": {\n' + ",\n".join(clusters) + "\n    }\n  }\n}\n")


YANKEE = route("yankee", "yankee", "yankee:read")
PROGRAM = """\
        options.AddPolicy(
            GatewayRateLimiterPolicies.Anonymous,
            context => Window(new Options
            {
                Limit = Budgets(context).AnonymousPermitLimit
            }));

        // Zulu's own count.
        options.AddPolicy(
            GatewayRateLimiterPolicies.ZuluOpen,
            context => Window(new Options
            {
                Limit = Budgets(context).ZuluOpenPermitLimit
            }));

        builder
            .AddPolicy(GatewayPermissions.YankeeRead, p => p.RequirePermission(GatewayPermissions.YankeeRead))
            .AddPolicy(GatewayPermissions.ZuluAdmin, p => p.RequirePermission(GatewayPermissions.ZuluAdmin))
"""
PROGRAM_LEFT = """\
        options.AddPolicy(
            GatewayRateLimiterPolicies.Anonymous,
            context => Window(new Options
            {
                Limit = Budgets(context).AnonymousPermitLimit
            }));

        builder
            .AddPolicy(GatewayPermissions.YankeeRead, p => p.RequirePermission(GatewayPermissions.YankeeRead))
"""
LIMITERS = """\
{
    /// <summary>For anybody.</summary>
    public const string Anonymous = "anonymous";

    /// <summary>Opening
    /// one.</summary>
    public const string ZuluOpen = "zulu-open";

    public static readonly IReadOnlyList<string> All = [Anonymous, ZuluOpen];
}
"""
LIMITERS_LEFT = """\
{
    /// <summary>For anybody.</summary>
    public const string Anonymous = "anonymous";

    public static readonly IReadOnlyList<string> All = [Anonymous];
}
"""
BUDGETS = """\
{
    public int AnonymousPermitLimit { get; init; } = 100;

    /// <summary>Openings.</summary>
    public int ZuluOpenPermitLimit { get; init; } = 10;
}
{
        if (options.AnonymousPermitLimit < 1)
            failures.Add($"{nameof(options.AnonymousPermitLimit)} must be at least one.");

        if (options.ZuluOpenPermitLimit < 1)
            failures.Add($"{nameof(options.ZuluOpenPermitLimit)} must be at least one.");

        return failures;
}
"""
BUDGETS_LEFT = """\
{
    public int AnonymousPermitLimit { get; init; } = 100;
}
{
        if (options.AnonymousPermitLimit < 1)
            failures.Add($"{nameof(options.AnonymousPermitLimit)} must be at least one.");

        return failures;
}
"""


class RouteFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="")

    def edited(self, updated: dict[str, str] | None = None) -> dict[str, str]:
        return route_files.without_routes(self.root, Names("Zulu"), UNIT, updated or {})

    def routes(self, routes: list[str], clusters: list[str]) -> None:
        self.write(route_files.ROUTES, route_file(routes, clusters))

    def test_the_routes_and_the_cluster_go_by_the_host_it_dials_with_their_comments(self):
        self.routes(
            [route("first", "renamed"), YANKEE, route("last", "renamed")],
            [cluster("yankee", "yankee-api"), cluster("renamed", "zulu-api", "zulu-worker")])

        self.assertEqual(
            self.edited(),
            {route_files.ROUTES: route_file([YANKEE], [cluster("yankee", "yankee-api")])})

    def test_a_cluster_that_dials_another_host_too_stays_with_its_routes(self):
        self.routes([route("zulu", "zulu")], [cluster("zulu", "zulu-api", "partner")])

        self.assertEqual(self.edited(), {})

    def test_a_permission_goes_with_the_last_route_that_names_it(self):
        permissions = 'x\n{{\n    public const string YankeeRead = "yankee:read";\n{0}}}\n'
        own = '    public const string ZuluAdmin = "zulu:admin";\n'
        self.write(route_files.PERMISSIONS, permissions.format(own))
        self.write(route_files.PROGRAM, PROGRAM)
        clusters = [cluster("yankee", "yankee-api"), cluster("zulu", "zulu-api")]
        self.routes([YANKEE, route("zulu", "zulu", "zulu:admin")], clusters)

        left = self.edited()

        self.assertEqual(left[route_files.PERMISSIONS], permissions.format(""))
        self.assertNotIn("ZuluAdmin", left[route_files.PROGRAM])
        self.assertIn("GatewayPermissions.YankeeRead, p =>", left[route_files.PROGRAM])

        self.routes([route("yankee", "yankee", "zulu:admin"), route("zulu", "zulu", "zulu:admin")], clusters)
        self.assertEqual(set(self.edited()), {route_files.ROUTES})

    def test_a_limiter_goes_with_its_registration_its_budget_and_every_line_that_sets_or_asserts_it(self):
        self.write(route_files.PERMISSIONS, '{\n    public const string ZuluAdmin = "zulu:admin";\n}\n')
        self.write(route_files.PROGRAM, PROGRAM.replace("\n", "\r\n"))
        self.write(route_files.LIMITERS, LIMITERS)
        self.write(route_files.BUDGETS, BUDGETS)
        self.write(route_files.BUDGET_SUITE, "budgets.AnonymousPermitLimit;\nbudgets.ZuluOpenPermitLimit;\n")
        for relative in route_files.STRESS:
            self.write(relative, "a:\n  RateLimits__AnonymousPermitLimit: 1\n  RateLimits__ZuluOpenPermitLimit: 1\n")
        self.routes(
            [
                YANKEE,
                route("zulu", "zulu", "zulu:admin", "zulu-open"),
                route("zulu2", "zulu", "anonymous", "anonymous")],
            [cluster("yankee", "yankee-api"), cluster("zulu", "zulu-api")])

        # The one an earlier step of the same removal has edited already is read as it left it.
        left = self.edited({route_files.STRESS[0]: "b:\n  RateLimits__ZuluOpenPermitLimit: 1\n"})

        self.assertEqual(left[route_files.PROGRAM], PROGRAM_LEFT.replace("\n", "\r\n"))
        self.assertEqual(left[route_files.LIMITERS], LIMITERS_LEFT)
        self.assertEqual(left[route_files.BUDGETS], BUDGETS_LEFT)
        self.assertEqual(left[route_files.BUDGET_SUITE], "budgets.AnonymousPermitLimit;\n")
        self.assertEqual(left[route_files.STRESS[0]], "b:\n")
        self.assertEqual(left[route_files.STRESS[1]], "a:\n  RateLimits__AnonymousPermitLimit: 1\n")

    def test_a_limiter_registered_another_way_is_refused(self):
        self.write(route_files.LIMITERS, LIMITERS)
        self.write(route_files.PROGRAM, "options.AddPolicy(GatewayRateLimiterPolicies.ZuluOpen, Window);\n")
        self.routes(
            [YANKEE, route("zulu", "zulu", limiter="zulu-open")],
            [cluster("yankee", "yankee-api"), cluster("zulu", "zulu-api")])

        with self.assertRaisesRegex(ScaffoldError, "opens on ZuluOpen"):
            self.edited()

    def test_the_suites_lists_the_composite_ports_and_the_switches_lose_the_service_alone(self):
        self.routes(
            [YANKEE, route("zulu", "zulu", "anonymous")],
            [cluster("yankee", "yankee-api"), cluster("zulu", "zulu-api")])
        line = '          "{0}": {{ "Destinations": {{ "d1": {{ "Address": "http://127.0.0.1:1/" }} }} }}{1}\n'
        self.write(route_files.COMPOSITE, line.format("yankee", ",") + line.format("zulu", ""))
        self.write(route_files.GRPC_SUITE, '    [\n        "/zulu.a.v1.A/B",\n        "/yankee.a.v1.A/B"\n    ];\n')
        self.write(
            route_files.ROUTE_SUITE,
            '            ["zulu"] =\n            [\n                "/v1/zulu"\n            ],\n'
            '            ["yankee"] = ["/v1/yankee"]\n'
            '                    "zulu GET,PUT anonymous",\n                    "zulus GET anonymous"\n')
        switches = '        new HashSet<string>(StringComparer.Ordinal) {{ {0} }};\n'
        self.write(route_files.SWITCHES, switches.format('"yankee", "zulu"'))

        left = self.edited()

        self.assertEqual(left[route_files.COMPOSITE], line.format("yankee", ""))
        self.assertEqual(left[route_files.GRPC_SUITE], '    [\n        "/yankee.a.v1.A/B"\n    ];\n')
        self.assertEqual(
            left[route_files.ROUTE_SUITE],
            '            ["yankee"] = ["/v1/yankee"]\n                    "zulus GET anonymous"\n')
        self.assertEqual(left[route_files.SWITCHES], switches.format('"yankee"'))
        for before, after in (('"zulu", "yankee"', '"yankee"'), ('"a", "zulu", "b"', '"a", "b"')):
            self.write(route_files.SWITCHES, switches.format(before))
            self.assertEqual(self.edited()[route_files.SWITCHES], switches.format(after))

    def test_every_unit_stops_waiting_for_what_the_removed_one_defined(self):
        self.write(UNIT, "services:\n  zulu-api:\n    image: a\n  probe-simulator:\n    image: b\n")
        waiting = "services:\n  yankee-api:\n    depends_on:\n{0}    image: c\n"
        own = "      zulu-api: { condition: service_started }\n      probe-simulator: { condition: service_healthy }\n"
        kept = "      sql: { condition: service_healthy }\n"
        self.write("deploy/compose/services/yankee.yml", waiting.format(own + kept))
        self.write("deploy/compose/services/xray.yml", waiting.format(own))

        self.assertEqual(
            self.edited(),
            {
                "deploy/compose/services/yankee.yml": waiting.format(kept),
                "deploy/compose/services/xray.yml": waiting.format("").replace("    depends_on:\n", ""),
            })

    def test_a_waits_comment_goes_when_no_wait_under_it_is_left(self):
        self.write(UNIT, "services:\n  zulu-api:\n    image: a\n")
        sql, zulu = ("      {}: {{ condition: service_healthy }}\n".format(name) for name in ("sql", "zulu-api"))
        own, shared = "      # Why Zulu,\n      # and when.\n", "      # Why both.\n"
        waiting = "services:\n  yankee-api:\n    depends_on:\n"
        for before, after in (
            (sql + own + zulu, sql),
            (sql + own + zulu + shared + sql, sql + shared + sql),
            (shared + zulu + sql, shared + sql),
            (shared + sql + zulu, shared + sql),
        ):
            with self.subTest(before=before):
                self.write("deploy/compose/services/yankee.yml", waiting + before)
                self.assertEqual(self.edited(), {"deploy/compose/services/yankee.yml": waiting + after})

    def test_the_chart_s_list_of_what_the_image_holds_loses_what_the_image_did(self):
        shipped = (
            '{{{{ define }}}}\n{{\n  "routes": [{0}],\n  "clusters": [{1}],\n  "suspendable": [{2}],\n'
            '  "permissions": [{3}],\n  "limiters": [{4}]\n}}\n')
        self.write(
            route_files.OWN_ROUTES,
            shipped.format(
                '"yankee", "zulu"',
                '"yankee", "zulu"',
                '"zulu"',
                '"yankee:read", "zulu:admin"',
                '"anonymous", "zulu-open"'))
        self.routes(
            [YANKEE, route("zulu", "zulu", "zulu:admin", "zulu-open")],
            [cluster("yankee", "yankee-api"), cluster("zulu", "zulu-api")])

        self.assertEqual(
            self.edited()[route_files.OWN_ROUTES],
            shipped.format('"yankee"', '"yankee"', "", '"yankee:read"', '"anonymous"'))

        # A worker has no route, and an operator may stop it all the same.
        self.routes([YANKEE], [cluster("yankee", "yankee-api")])
        left = self.edited()[route_files.OWN_ROUTES]
        self.assertIn('"routes": ["yankee", "zulu"]', left)
        self.assertIn('"suspendable": []', left)

    def test_a_tree_without_a_gateway_is_left_alone(self):
        self.assertEqual(self.edited(), {})


if __name__ == "__main__":
    unittest.main()
