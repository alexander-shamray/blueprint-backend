"""check.py's per-service outbox-gauge check, over a throwaway source tree."""

import json
import pathlib
import shutil
import tempfile
import unittest
from unittest import mock

import check

DISPATCHER = "services.AddHostedService<OutboxDispatcher>();"
METRICS = "services.AddSingleton<OutboxMetrics>();"
UNINSTRUMENTED = "Svc hosts OutboxDispatcher and registers no OutboxMetrics"


class OutboxMetricsTests(unittest.TestCase):
    def tree(self, registrations: str, domain: bool = True) -> pathlib.Path:
        """A src/Services tree holding one service, `Svc`, whose infrastructure registers `registrations`."""
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        service = root / "src" / "Services" / "Svc"
        if domain:
            (service / "Svc.Domain").mkdir(parents=True)
            (service / "Svc.Domain" / "Svc.Domain.csproj").write_text("<Project />\n", encoding="utf-8")
        infrastructure = service / "Svc.Infrastructure"
        infrastructure.mkdir(parents=True)
        (infrastructure / "DependencyInjection.cs").write_text(registrations, encoding="utf-8")
        return root

    def failures_for(self, root: pathlib.Path) -> list[str]:
        """Every failure the check raises over `root`, with the real tree's exemptions set aside."""
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "OUTBOX_METRICS_EXEMPT", {}),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_outbox_metrics_per_service()
            return list(failures)

    def test_a_service_registering_both_is_instrumented(self) -> None:
        found = self.failures_for(self.tree(f"{DISPATCHER}\n{METRICS}\n"))

        self.assertFalse([f for f in found if f.startswith("Svc ")], found)

    def test_a_dispatcher_without_the_metrics_is_refused(self) -> None:
        """The control for the cases below: it is the same shape with the registration absent."""
        found = self.failures_for(self.tree(f"{DISPATCHER}\n"))

        self.assertTrue(any(f.startswith(UNINSTRUMENTED) for f in found), found)

    def test_a_line_commented_out_registration_is_not_one(self) -> None:
        found = self.failures_for(self.tree(f"{DISPATCHER}\n// {METRICS}\n"))

        self.assertTrue(any(f.startswith(UNINSTRUMENTED) for f in found), found)

    def test_a_block_commented_out_registration_is_not_one(self) -> None:
        found = self.failures_for(self.tree(f"{DISPATCHER}\n/* {METRICS} */\n"))

        self.assertTrue(any(f.startswith(UNINSTRUMENTED) for f in found), found)

    def test_a_comment_naming_the_dispatcher_does_not_make_a_host(self) -> None:
        """Counted, it would add a service with no Domain project to the hosts and fail the other direction."""
        found = self.failures_for(self.tree(f"// {DISPATCHER}\n", domain=False))

        self.assertFalse([f for f in found if f.startswith("Svc ")], found)
        self.assertTrue(any("found no service hosting OutboxDispatcher" in f for f in found), found)


ENGINE = "import {\n    rows,\n    unconfigured,\n} from './journey.js';\n"
JOURNEY = """\
// /api/v1/gone is only talked about.
export const SCENARIOS = { command: { exec: 'visit' } };
export function unconfigured() {}
export function visit() { http.get(`${__ENV.BASE_URL}/api/v1/things/${id}`); }
export function rows(window) {
    instantQuery(`sum(increase(things_total[${window}])) or vector(0)`);
    return [{ query: `max(things_total{service_name="Svc.Api"}) / ` +
        `sum(things_total)`, limit: 1 }];
}
"""


class LoadRunTests(unittest.TestCase):
    """Check 12, over a made-up run: what it asks for is served, what it reads is published."""

    def failures_for(self, journey: str, engine: str = ENGINE, **extra: str) -> list[str]:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        for relative, text in {
            check.GATEWAY_ROUTES:
                '{ // "Path": "/api/v1/gone"\n "Match": { "Path": "/api/v1/things/{**catch-all}" } }',
            "src/Services/Svc/Svc.Api/Svc.Api.csproj": "<Project />",
            "deploy/observability/slo/slo.js": engine,
            "deploy/observability/slo/journey.js": journey,
            **{f"deploy/observability/slo/{name}.js": text for name, text in extra.items()},
        }.items():
            (root / relative).parent.mkdir(parents=True, exist_ok=True)
            (root / relative).write_text(text, encoding="utf-8")
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "LOAD_RUNS", ("slo",)),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_load_runs({"things_total"})
            return list(failures)

    def test_a_journey_over_what_is_there_passes(self) -> None:
        self.assertEqual(self.failures_for(JOURNEY), [])

    def test_each_thing_the_platform_lacks_is_named(self) -> None:
        for present, absent, expected in (
            ("/api/v1/things/", "/api/v1/thingsold/", "asks for /api/v1/thingsold/, which no route"),
            ("sum(things_total)", "sum(others_total)", "reads `others_total`"),
            ("increase(things_total", "increase(others_total", "reads `others_total`"),
            ("Svc.Api", "Gone.Api", "the series of Gone.Api, which is no project"),
            ("function unconfigured", "function configured", "exports no unconfigured"),
            ("exec: 'visit'", "exec: 'browse'", "exports no browse"),
            ("query: `max", "query: expression(`max", "a query QUERY_TEXT cannot read"),
        ):
            with self.subTest(absent=absent):
                found = self.failures_for(JOURNEY.replace(present, absent))

                self.assertEqual(len(found), 1, found)
                self.assertIn(expected, found[0])

    def test_the_text_that_takes_a_journeys_place_gives_the_engine_every_name_too(self) -> None:
        stand_in = {"no-journey": "export function unconfigured() {}\n"}

        self.assertEqual(
            self.failures_for(JOURNEY, **stand_in),
            ["slo/no-journey.js exports no rows, which the run takes from it"])

    def test_an_engine_that_takes_no_journey_is_refused(self) -> None:
        self.assertIn("takes nothing from journey.js", self.failures_for(JOURNEY, engine="")[0])


class RemovedServiceTests(unittest.TestCase):
    """What tools/remove-service leaves: no service at all, and a chapter naming a runbook it deleted (ADR-448)."""

    def setUp(self) -> None:
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)

    def test_a_services_directory_emptied_on_purpose_passes_and_an_unmarked_one_does_not(self) -> None:
        services = self.root / "src" / "Services"
        services.mkdir(parents=True)
        for marker, expected in ((None, 1), (".gitkeep", 0), ("notes.md", 1)):
            with (
                self.subTest(marker=marker),
                mock.patch.object(check, "ROOT", self.root),
                mock.patch.object(check, "failures", []) as failures,
            ):
                if marker:
                    (services / marker).touch()
                check.check_outbox_metrics_per_service()
                self.assertEqual(len(failures), expected, failures)

    def failures_for(self, listed: str, on_disk: set[str]) -> list[str]:
        """Check 9 over a chapter that names kept.md and gone.md in both spellings."""
        chapter, removed = self.root / "chapter.md", self.root / "removed-runbooks.txt"
        chapter.write_text("`docs/runbooks/kept.md` `kept.md` `docs/runbooks/gone.md` `gone.md`\n", encoding="utf-8")
        removed.write_text(listed, encoding="utf-8")
        with (
            mock.patch.object(check, "CHAPTER", chapter),
            mock.patch.object(check, "REMOVED_RUNBOOKS", removed),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_chapter_inventories(on_disk)
            return list(failures)

    def test_a_listed_runbook_may_be_off_the_disk_and_an_unlisted_one_may_not(self) -> None:
        self.assertEqual(self.failures_for("# why\ngone.md\n", {"kept.md"}), [])
        self.assertEqual(len(self.failures_for("# why\n", {"kept.md"})), 2)

    def test_a_line_for_a_runbook_on_disk_or_out_of_the_chapter_is_refused(self) -> None:
        for listed, on_disk, expected in (
            ("gone.md\n", {"kept.md", "gone.md"}, "gone.md is in docs/runbooks"),
            ("gone.md\nother.md\n", {"kept.md"}, "no longer names other.md"),
        ):
            with self.subTest(expected):
                found = self.failures_for(listed, on_disk)
                self.assertEqual(len(found), 1, found)
                self.assertIn(expected, found[0])


class InstrumentUnitTests(unittest.TestCase):
    """A unit outside UNIT_SUFFIX and not an annotation is refused rather than dropped."""

    def instruments(self, unit: str) -> tuple[set[str], list[str]]:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "src").mkdir()
        (root / "src" / "Metrics.cs").write_text(
            f'_d = meter.CreateHistogram<double>("request.duration", unit: "{unit}");\n',
            encoding="utf-8")
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            return check.declared_instruments(), list(failures)

    def test_a_mapped_unit_becomes_its_suffix(self) -> None:
        names, found = self.instruments("s")

        self.assertEqual([], found)
        self.assertIn("request_duration_seconds_bucket", names)

    def test_the_unit_one_makes_a_ratio_of_a_gauge_alone(self) -> None:
        for kind, series in (("Gauge", "pool_use_ratio"), ("Counter", "pool_use_total"), ("UpDownCounter", "pool_use")):
            with self.subTest(kind=kind):
                self.assertEqual({series}, check.exported_series("pool.use", kind, "1"))
        self.assertIn("pool_use_bucket", check.exported_series("pool.use", "Histogram", "1"))

    def test_a_suffix_the_name_already_ends_in_is_not_doubled(self) -> None:
        self.assertEqual({"cache_hit_ratio"}, check.exported_series("cache.hit_ratio", "Gauge", "1"))
        self.assertEqual({"queue_wait_seconds"}, check.exported_series("queue.wait.seconds", "Gauge", "s"))

    def test_an_annotation_unit_is_dropped(self) -> None:
        names, found = self.instruments("{request}")

        self.assertEqual([], found)
        self.assertIn("request_duration_bucket", names)

    def test_a_semicolon_inside_a_description_does_not_end_the_arguments(self) -> None:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "src").mkdir()
        (root / "src" / "Metrics.cs").write_text(
            '_c = meter.CreateCounter<long>("relay.unavailable", unit: "{attempt}",\n'
            '    description: "A \\"fault; the row backs off.");\n',
            encoding="utf-8")
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            names = check.declared_instruments()

        self.assertEqual([], list(failures))
        self.assertIn("relay_unavailable_total", names)

    def declared(self, source: str) -> tuple[set[str], list[str]]:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "src").mkdir()
        (root / "src" / "Metrics.cs").write_text(source, encoding="utf-8")
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            return check.declared_instruments(), list(failures)

    def test_a_positional_unit_is_refused_rather_than_read_as_none(self) -> None:
        names, found = self.declared('_d = meter.CreateHistogram<double>("request.duration", "ms");\n')

        self.assertTrue(any("by position" in f for f in found), found)
        self.assertNotIn("request_duration_bucket", names)

    def test_a_description_continued_across_lines_is_not_positional(self) -> None:
        names, found = self.declared(
            '_c = meter.CreateCounter<long>("relay.sent", unit: "{send}",\n'
            '    description: "One half, " +\n        "and the other.");\n')

        self.assertEqual([], found)
        self.assertIn("relay_sent_total", names)

    def test_an_instrument_named_otherwise_than_first_is_counted_and_refused(self) -> None:
        for call in (
            'meter.CreateCounter<long>(name: "relay.sent");',
            "meter.CreateCounter<long>(RelaySent);",
            '[meter.CreateCounter<long>("relay.sent", unit: "{send}")];'
        ):
            with self.subTest(call=call):
                _, found = self.declared(f"_c = {call}\n")

                self.assertTrue(any("1 instrument call(s)" in f for f in found), found)

    def test_a_unit_that_is_not_a_literal_is_refused(self) -> None:
        for call, refusal in (
                ('CreateHistogram<double>("x.duration", unit: Units.Seconds);', "not a string literal"),
                ('CreateHistogram<double>("x.duration", Units.Seconds);', "by position"),
                ('CreateHistogram<double>("x.duration", global::Units.Seconds);', "by position"),
                ('CreateObservableGauge("x.duration", observeValue: () => 1, "s");', "by position"),
                ('CreateObservableGauge("x.duration", () => { return Read(); }, unit: "s");', "cannot be read"),
                ('CreateHistogram<double>("x.duration" + Suffix, unit: "s");', "cannot be read"),
                ('CreateHistogram<double>("x.duration".ToLowerInvariant(), unit: "s");', "cannot be read")):
            with self.subTest(call=call):
                names, found = self.declared(f"_d = meter.{call}\n")

                self.assertTrue(any(refusal in f for f in found), found)
                self.assertNotIn("x_duration_bucket", names)
                self.assertNotIn("x_duration", names)

    def test_strings_inside_tags_or_a_callback_are_not_a_unit(self) -> None:
        names, found = self.declared(
            '_c = meter.CreateCounter<long>("relay.sent", unit: "{send}", description: "Sends.",\n'
            '    tags: new Dictionary<string, object?> { ["lane"] = "x" });\n'
            '_g = meter.CreateObservableGauge("relay.depth", () => Read(unit: "s"), unit: "{message}");\n')

        self.assertEqual([], found)
        self.assertIn("relay_sent_total", names)
        self.assertIn("relay_depth", names)

    def test_an_unmapped_unit_is_refused(self) -> None:
        names, found = self.instruments("ms")

        self.assertTrue(any("unit 'ms'" in f for f in found), found)
        self.assertNotIn("request_duration_bucket", names)


class ParseRulesTests(unittest.TestCase):
    def rules(self, text: str) -> list[dict[str, object]]:
        """What parse_rules reads from a rules file holding `text`."""
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        path = root / "rules.yml"
        path.write_text(text, encoding="utf-8")
        return check.parse_rules(path)

    def test_a_block_expression_keeps_a_line_that_opens_with_a_subtraction(self) -> None:
        found = self.rules(
            "groups:\n"
            "  - name: g\n"
            "    rules:\n"
            "      - alert: Gap\n"
            "        expr: |\n"
            "          sum(rate(sent_total[5m]))\n"
            "          - sum(rate(acked_total[5m]))\n"
            "          > 0\n"
            "        for: 5m\n"
            "        annotations:\n"
            "          runbook_url: https://example.invalid/gap.md\n")

        self.assertEqual(
            found,
            [{
                "alert": "Gap",
                "expr": "sum(rate(sent_total[5m])) - sum(rate(acked_total[5m])) > 0",
                "runbook": "https://example.invalid/gap.md",
            }])


class DashboardTests(unittest.TestCase):
    def test_a_panel_inside_a_collapsed_row_is_checked(self) -> None:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "dashboards").mkdir()
        (root / "dashboards" / "rows.json").write_text(
            '{"panels": [{"type": "row", "collapsed": true,'
            ' "panels": [{"targets": [{"expr": "sum(unpublished_total)"}]}]}]}',
            encoding="utf-8")

        with (
            mock.patch.object(check, "OBSERVABILITY", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_dashboards(set())

        self.assertTrue(any("`unpublished_total`" in f for f in failures), failures)

    def variable_failures(self, query: object, kind: str = "prometheus") -> list[str]:
        """What the gate says of one templating variable, `known_total` being the only published series."""
        variable = {"name": "service", "type": "query", "datasource": {"type": kind}, "query": query}
        with mock.patch.object(check, "failures", []) as failures:
            check.check_variables("one.json", [variable], {"known_total"})
            return list(failures)

    def test_a_variable_over_an_unpublished_series_is_refused_in_each_form(self) -> None:
        for query in (
            "label_values(gone_total, service_name)",
            'label_values(gone_total{lane="Broker"}, service_name)',
            'label_values({__name__=~"known_total|gone_total"}, service_name)',
            {"query": "label_values(gone_total, service_name)", "refId": "A"},
            "query_result(sum by (service_name) (gone_total))"
        ):
            with self.subTest(query=query):
                found = self.variable_failures(query)

                self.assertEqual(1, len(found), found)
                self.assertIn("`gone_total`", found[0])

    def test_a_variable_over_a_published_series_or_none_passes(self) -> None:
        for query in ("label_values(known_total, service_name)", "label_values(service_name)", "label_names()"):
            with self.subTest(query=query):
                self.assertEqual([], self.variable_failures(query))

    def test_a_variable_query_this_cannot_read_is_refused(self) -> None:
        self.assertIn("cannot read", self.variable_failures("metrics(gone.*)")[0])

    def test_a_variable_over_another_source_is_not_read_as_prometheus(self) -> None:
        self.assertEqual([], self.variable_failures("anything", "loki"))

    def test_the_gate_reads_a_dashboards_variables(self) -> None:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "dashboards").mkdir()
        (root / "dashboards" / "one.json").write_text(
            json.dumps({
                "templating": {"list": [{"name": "s", "type": "query", "query": "label_values(gone_total, a)"}]},
                "panels": [{"targets": [{"expr": "sum(known_total)"}]}],
            }),
            encoding="utf-8")

        with (
            mock.patch.object(check, "OBSERVABILITY", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_dashboards({"known_total"})

        self.assertEqual(1, len(failures), failures)


class PublishedImageTests(unittest.TestCase):
    """ADR-279's image carries what the gate judged: the loaded rules, the dashboards, and nothing else."""

    RULES = "COPY deploy/observability/alerts/platform-alerts.yaml /alerts/\n"
    DASHBOARDS = "COPY deploy/observability/dashboards/ /dashboards/\n"

    def failures_for(self, copies: str) -> list[str]:
        with tempfile.TemporaryDirectory() as folder:
            dockerfile = pathlib.Path(folder) / "Dockerfile"
            dockerfile.write_text(f"FROM scratch\n{copies}", encoding="utf-8")
            with (
                mock.patch.object(check, "DOCKERFILE", dockerfile),
                mock.patch.object(check, "failures", []) as failures,
            ):
                check.check_published_image()
                return list(failures)

    def test_the_loaded_rules_and_the_dashboards_pass(self) -> None:
        self.assertEqual(self.failures_for(self.RULES + self.DASHBOARDS), [])

    def test_the_whole_alerts_directory_is_refused(self) -> None:
        """It holds awaiting-signal.yaml, whose rules cannot fire."""
        found = self.failures_for(self.RULES.replace("platform-alerts.yaml", "") + self.DASHBOARDS)

        self.assertEqual(len(found), 1, found)

    def test_a_missing_or_unreadable_copy_is_refused(self) -> None:
        for copies in (
            self.RULES,
            "",
            self.RULES + self.DASHBOARDS + "COPY --chown=1 a b /c/\n",
            self.RULES + self.DASHBOARDS + "ADD docs/ /docs/\n"
        ):
            with self.subTest(copies=copies):
                self.assertEqual(len(self.failures_for(copies)), 1)

    def test_a_file_the_copy_takes_and_the_gate_does_not_judge_is_refused(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            dashboards = pathlib.Path(folder) / "dashboards"
            (dashboards / "team").mkdir(parents=True)
            for name in ("judged.json", "notes.md", "team/nested.json"):
                (dashboards / name).write_text("{}", encoding="utf-8")
            with mock.patch.object(check, "OBSERVABILITY", pathlib.Path(folder)):
                found = self.failures_for(self.RULES + self.DASHBOARDS)

        self.assertEqual([f.split(":")[0] for f in found], ["dashboards/notes.md", "dashboards/team/nested.json"])


class CorrelationDashboardTests(unittest.TestCase):
    def failures(self, *targets: tuple[str, dict[str, str]]) -> list[str]:
        """What check_dashboards says of one dashboard with a panel per (datasource type, target)."""
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "dashboards").mkdir()
        (root / "dashboards" / "one.json").write_text(
            json.dumps({
                "templating": {"list": [{"name": "correlation_id", "type": "textbox"}]},
                "panels": [{"datasource": {"type": kind}, "targets": [target]} for kind, target in targets],
            }),
            encoding="utf-8")

        with (
            mock.patch.object(check, "OBSERVABILITY", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_dashboards(set())

        return failures

    def test_a_log_query_and_a_trace_query_are_not_read_as_metrics(self) -> None:
        found = self.failures(
            ("loki", {"expr": '{service_name=~".+"} | CorrelationId="$correlation_id"'}),
            ("loki", {"expr": '{service_name=~".+"} | trace_id="${correlation_id}"'}),
            ("tempo", {"query": "$correlation_id"}))

        self.assertEqual(found, [])

    def test_a_name_the_middleware_does_not_write_is_refused(self) -> None:
        found = self.failures(
            ("loki", {"expr": '{service_name=~".+"} | CorrelationId="$correlation_id"'}),
            ("loki", {"expr": '{service_name=~".+"} | correlation_id="$correlation_id"'}))

        self.assertTrue(any("`correlation_id`" in f for f in found), found)

    def test_a_wrong_name_is_refused_however_the_variable_is_spelled(self) -> None:
        for value in ('`$correlation_id`', '"${correlation_id:raw}"', '".*$correlation_id.*"'):
            with self.subTest(value=value):
                found = self.failures(
                    ("loki", {"expr": '{service_name=~".+"} | CorrelationId="$correlation_id"'}),
                    ("loki", {"expr": '{service_name=~".+"} | RequestId=~' + value}))

                self.assertTrue(any("`RequestId`" in f for f in found), found)

    def test_a_data_source_named_as_a_string_is_refused_rather_than_a_crash(self) -> None:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "dashboards").mkdir()
        (root / "dashboards" / "old.json").write_text(
            '{"panels": [{"datasource": "Loki", "targets": [{"expr": "x"}]}]}',
            encoding="utf-8")

        with (
            mock.patch.object(check, "OBSERVABILITY", root),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_dashboards(set())

        self.assertTrue(any("`Loki`" in f for f in failures), failures)

    def test_a_dashboard_that_never_filters_on_the_scope_key_is_refused(self) -> None:
        found = self.failures(("loki", {"expr": '{service_name=~".+"} | trace_id="$correlation_id"'}))

        self.assertTrue(any("no log query" in f for f in found), found)

    def test_a_data_source_the_gate_cannot_judge_is_refused(self) -> None:
        found = self.failures(("elasticsearch", {"query": "anything"}))

        self.assertTrue(any("`elasticsearch`" in f for f in found), found)

    def test_the_scope_key_is_read_from_the_middleware(self) -> None:
        self.assertEqual(check.correlation_scope_key(), "CorrelationId")


class LabelTests(unittest.TestCase):
    """Check 11, over one source file with a counter, a histogram and a gauge."""

    SOURCE = '''
        private readonly Counter<long> _ended;
        _ended = meter.CreateCounter<long>("jobs.ended", unit: "{job}");
        _wait = meter.CreateHistogram<double>("jobs.wait", unit: "s");
        meter.CreateObservableGauge("jobs.open", () => Read("lane"), unit: "{job}");
        public const string Done = "done";
        public const string Lost = "lost";
        // public const string Ghost = "ghost";
        public void Ended(string how) => _ended.Add(1, new KeyValuePair<string, object?>("outcome", how));
        public void Waited(double s) => _wait.Record(s, new KeyValuePair<string, object?>("job.kind", "x"));
    '''

    VALUES = {("jobs_ended", "outcome"): [("Metrics.cs", check.CONSTANTS)]}

    def tree(self) -> pathlib.Path:
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        (root / "src").mkdir()
        (root / "src" / "Metrics.cs").write_text(self.SOURCE, encoding="utf-8")
        (root / "dashboards").mkdir()
        return root

    def failures(self, *expressions: str, panel: str = "", values: dict | None = None) -> list[str]:
        """What check_labels says of these rules and one panel, less the stale-entry line when nothing matches."""
        root = self.tree()
        (root / "dashboards" / "one.json").write_text(
            json.dumps({"panels": [{"type": "row", "panels": [{"targets": [{"expr": panel}]}]}]}),
            encoding="utf-8")
        with (
            mock.patch.object(check, "ROOT", root),
            mock.patch.object(check, "OBSERVABILITY", root),
            mock.patch.object(check, "LABEL_VALUES", self.VALUES if values is None else values),
            mock.patch.object(check, "failures", []) as failures,
        ):
            check.check_labels([{"alert": "Rule", "expr": expression} for expression in expressions])
            return [f for f in failures if values is not None or not f.startswith("LABEL_VALUES: no rule")]

    def test_what_the_code_writes_passes(self) -> None:
        self.assertEqual(
            [],
            self.failures(
                'sum by (service_name, outcome) (increase(jobs_ended_total{outcome=~"done|lost"}[5m])) > 0',
                'sum(rate(jobs_ended_total{outcome!="done"}[5m])) by (outcome)',
                "histogram_quantile(0.9, sum by (service_name, job_kind, le) (rate(jobs_wait_seconds_bucket[5m])))",
                "max by (lane) (jobs_open) > 0",
                'label_replace(max by (queue) (rabbitmq_queue_messages{queue=~".+_(a|b)"}), "team", "$1", "queue", "(.+)")'
                " * on (team) group_left (team) vector(1)"))

    def test_a_label_the_metric_is_not_written_with_is_refused(self) -> None:
        for expression in (
            "sum by (service_name, reason) (increase(jobs_ended_total[5m])) > 0",
            "sum(increase(jobs_ended_total[5m])) by (reason) > 0",
            'sum(increase(jobs_ended_total{reason="x"}[5m])) > 0',
            'label_replace(jobs_open, "team", "$1", "reason", "(.+)")'
        ):
            with self.subTest(expression=expression):
                found = self.failures(expression)

                self.assertEqual(1, len(found), found)
                self.assertIn("`reason`", found[0])

    def test_a_label_is_read_from_its_own_instrument_and_not_a_neighbour_in_the_file(self) -> None:
        self.assertIn("`outcome`", self.failures("sum by (outcome) (jobs_wait_seconds_count)")[0])
        self.assertIn("`le`", self.failures("sum by (le) (jobs_wait_seconds_count)")[0])

    def test_a_label_is_read_from_the_aggregation_it_groups_and_not_the_rest_of_the_rule(self) -> None:
        found = self.failures("sum by (outcome) (jobs_wait_seconds_count) > sum by (outcome) (jobs_ended_total)")

        self.assertEqual(1, len(found), found)

    def test_a_join_label_is_asked_of_each_side(self) -> None:
        for expression, refused in (
            ("jobs_open and on (reason) jobs_ended_total", 2),
            ("jobs_ended_total unless on (outcome) jobs_wait_seconds_count", 1),
            ("jobs_wait_seconds_count unless on (outcome) jobs_ended_total", 1),
            ("jobs_ended_total unless on (service_name) jobs_open unless on (job_kind) jobs_wait_seconds_count", 1),
            ("jobs_ended_total * on (service_name) group_left (job_kind) jobs_ended_total", 1),
            ("jobs_ended_total * on (service_name) group_left (job_kind) jobs_wait_seconds_count", 0),
            ("jobs_wait_seconds_count * on (service_name) group_right (job_kind) jobs_ended_total", 0),
            ("jobs_ended_total unless ignoring (outcome) jobs_wait_seconds_count", 0),
            ("sum(jobs_ended_total unless on (outcome) jobs_ended_total) > 0 or jobs_wait_seconds_count", 0)
        ):
            with self.subTest(expression=expression):
                self.assertEqual(refused, len(self.failures(expression)), self.failures(expression))

    def test_a_value_nothing_records_is_refused_each_alternative_on_its_own(self) -> None:
        for value in ("gone", "ghost", "done|gone"):
            with self.subTest(value=value):
                found = self.failures(f'jobs_ended_total{{outcome=~"{value}"}} > 0')

                self.assertEqual(1, len(found), found)
                self.assertIn("a value nothing records", found[0])

    def test_a_panel_inside_a_collapsed_row_is_judged_and_its_variable_is_not(self) -> None:
        self.assertEqual([], self.failures(panel='jobs_ended_total{service_name=~"$service", outcome=~"$outcome"}'))
        self.assertIn("one.json", self.failures(panel='jobs_ended_total{outcome="gone"}')[0])

    def test_a_value_with_no_source_declared_is_refused(self) -> None:
        self.assertIn("LABEL_VALUES does not find", self.failures('jobs_open{lane="Local"} > 0')[0])

    def test_a_selector_with_no_metric_is_refused(self) -> None:
        self.assertIn("no metric name", self.failures('{outcome="done"} > 0')[0])

    def test_an_entry_that_lost_its_source_or_its_reader_is_refused(self) -> None:
        lost = {("jobs_ended", "outcome"): [("Metrics.cs", r'enum "([^"]+)"')]}

        self.assertIn("lost its source", self.failures("jobs_open", values=lost)[0])
        self.assertIn("Remove the entry", self.failures("jobs_open", values=self.VALUES)[0])


if __name__ == "__main__":
    unittest.main()
