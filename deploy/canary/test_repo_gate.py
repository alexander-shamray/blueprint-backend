"""The repository gate behind `canary.py check`."""

from __future__ import annotations

import contextlib
import io
import json
import os
import re
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import analysis
import csharp_sources
import descriptor_model
import read_prometheus
import repo_gate
from canary_testing import service_tree


class SignalTests(unittest.TestCase):
    """What each workload is judged on, and what the gate holds that to."""

    def setUp(self) -> None:
        self.document = descriptor_model.load_plan()

    def workload(self, name: str) -> dict:
        return descriptor_model.entries(self.document["workloads"])[name]

    def test_every_workload_declares_a_signal_it_actually_receives(self) -> None:
        """Inventory is the sharp case: its HTTP surface is the admin route,
        and its commands and events arrive on the broker, so HTTP alone judges
        none of its work. The edge consumes nothing."""
        declared = {
            name: set(entry.get("signals", []))
            for name, entry in descriptor_model.entries(self.document["workloads"]).items()
        }

        self.assertEqual(declared["inventory-api"], {"consume"})
        self.assertEqual(declared["payments-api"], {"consume"})
        self.assertEqual(declared["ordering-api"], {"http", "consume", "saga"})
        self.assertEqual(declared["gateway"], {"http"})
        self.assertEqual(declared["web-bff"], {"http", "consume"})
        self.assertEqual(declared["catalog-api"], {"http"})

    def test_a_workload_with_no_signal_fails_the_plan(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["gateway"]["signals"] = []

        failures = repo_gate.check(document)

        self.assertTrue(any("declares no signal" in f for f in failures), failures)

    def _unjudged_gateway(self, **fields) -> dict:
        document = json.loads(json.dumps(self.document))
        gateway = document["workloads"]["gateway"]
        gateway["signals"] = []
        gateway.update(fields)
        return document

    def test_a_workload_with_no_signal_is_told_to_leave_the_ladder(self) -> None:
        failures = repo_gate.check(self._unjudged_gateway(httpExemption="nothing reaches it"))

        self.assertTrue(any("declares no signal" in f and "offLadder" in f for f in failures), failures)

    def test_a_workload_with_no_signal_may_roll_in_place(self) -> None:
        """ADR-250: nothing arrives at it, so no rung could judge it, and it never climbs one."""
        worker = self.document["workloads"]["payments-worker"]
        self.assertEqual([], worker["signals"])
        self.assertIn("offLadder", worker)

        failures = repo_gate.check(self.document)

        self.assertEqual([], [f for f in failures if "workloads.payments-worker" in f], failures)

    def test_a_workload_something_arrives_at_cannot_argue_its_way_off_the_ladder(self) -> None:
        """The premise is the chart's to state: a Service or a broker account is somewhere work arrives."""
        document = self._unjudged_gateway(httpExemption="nothing reaches it", offLadder="nothing to judge it on")

        failures = repo_gate.check(document)

        self.assertTrue(
            any("workloads.gateway" in f and "nothing arrives at" in f and "service" in f for f in failures),
            failures)

    def test_a_worker_with_a_broker_account_cannot_leave_the_ladder_unjudged(self) -> None:
        document = json.loads(json.dumps(self.document))
        shipping = document["workloads"]["shipping"]
        shipping["signals"] = []
        shipping["offLadder"] = "nothing to judge it on"

        failures = repo_gate.check(document)

        self.assertTrue(any("workloads.shipping" in f and "under broker:" in f for f in failures), failures)

    def test_a_workload_with_no_signal_still_argues_its_http_exemption(self) -> None:
        failures = repo_gate.check(self._unjudged_gateway(offLadder="nothing to judge it on"))

        self.assertTrue(any("workloads.gateway" in f and "httpExemption" in f for f in failures), failures)

    def test_a_workload_declaring_an_unknown_signal_fails(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["gateway"]["signals"] = ["grpc"]

        failures = repo_gate.check(document)

        self.assertTrue(any("'grpc'" in f for f in failures), failures)


class HttpExemptionTests(unittest.TestCase):
    """Every workload is an ASP.NET Core host, so leaving its HTTP traffic
    unjudged is a decision the plan argues rather than an omission."""

    def setUp(self) -> None:
        self.document = descriptor_model.load_plan()

    def test_a_workload_without_http_and_without_an_argument_fails(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["inventory-api"].pop("httpExemption", None)

        failures = repo_gate.check(document)

        self.assertTrue(any("inventory-api" in f and "httpExemption" in f for f in failures), failures)

    def test_an_empty_http_exemption_fails(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["inventory-api"]["httpExemption"] = "  "

        failures = repo_gate.check(document)

        self.assertTrue(any("inventory-api" in f for f in failures), failures)

    def test_an_http_exemption_beside_a_declared_http_signal_fails(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["gateway"]["httpExemption"] = "unneeded"

        failures = repo_gate.check(document)

        self.assertTrue(any("gateway" in f for f in failures), failures)


class VouchingTests(unittest.TestCase):
    """Check 5, over a series no loaded alert reads."""

    ALERTS = (
        "  - alert: X\n    expr: http_server_request_duration_seconds_count\n"
        "  - alert: Y\n    expr: max by (service_name) (outbox_pending_count) > 0\n"
    )

    def root_with(self, registration: str, alerts_text: str | None = None) -> Path:
        """A throwaway tree holding just the two files check 5 reads."""
        tmp = Path(tempfile.mkdtemp())
        alerts = tmp / "deploy" / "observability" / "alerts"
        alerts.mkdir(parents=True)
        (alerts / "platform-alerts.yaml").write_text(
            self.ALERTS if alerts_text is None else alerts_text,
            encoding="utf-8")
        web = tmp / "src" / "BuildingBlocks" / "Common.Web"
        web.mkdir(parents=True)
        (web / "ObservabilityExtensions.cs").write_text(registration, encoding="utf-8")
        return tmp

    def test_a_meter_registration_vouches_for_a_declared_series(self) -> None:
        root = self.root_with('.AddMeter("MassTransit")\n')

        failures = repo_gate._metrics_are_vouched_for(["messaging_masstransit_consume_ea_total"], root, root)

        self.assertEqual(failures, [])

    def test_removing_the_registration_unvouches_it(self) -> None:
        """The declaration is not a free pass: what makes the series real is
        the meter this platform collects, so deleting that line goes red."""
        root = self.root_with('.AddMeter("Commerce.Messaging")\n')

        failures = repo_gate._metrics_are_vouched_for(["messaging_masstransit_consume_ea_total"], root, root)

        self.assertTrue(any("MassTransit" in f for f in failures), failures)

    def test_a_registration_left_in_a_comment_or_a_string_vouches_for_nothing(self) -> None:
        """What collects the series is a live call, so the text of one that
        was commented out, or quoted, is not a registration."""
        for registration in (
            '// .AddMeter("MassTransit")\n',
            '/* .AddMeter("MassTransit") */\n',
            'var note = ".AddMeter(\\"MassTransit\\")";\n',
        ):
            with self.subTest(registration=registration):
                root = self.root_with(registration)

                failures = repo_gate._metrics_are_vouched_for(["messaging_masstransit_consume_ea_total"], root, root)

                self.assertTrue(any("MassTransit" in f for f in failures), failures)

    def test_a_series_the_instrument_does_not_export_is_refused(self) -> None:
        """Each spelling is the instrument's own exported name or nothing: a
        counter exports no `_count`, and a millisecond histogram no
        `_seconds` bucket, however near the prefix."""
        root = self.root_with('.AddMeter("MassTransit")\n')
        for metric in (
            "messaging_masstransit_consume_count_total",
            "messaging_masstransit_consume_duration_seconds_bucket",
            "messaging_masstransit_consume_total",
        ):
            with self.subTest(metric=metric):
                failures = repo_gate._metrics_are_vouched_for([metric], root, root)

                self.assertTrue(failures)

    def test_every_table_entry_is_its_instruments_exported_spelling(self) -> None:
        """The table is data a reviewer reads, so each key is derived again
        here from its instrument, kind and unit, and each instrument is one
        the pinned version declares."""
        for series, (meter, instrument, kind, unit) in analysis.EXPORTED_SERIES.items():
            with self.subTest(series=series):
                self.assertIn(instrument, analysis.METER_INSTRUMENTS[meter])
                self.assertIn(series, analysis.exported_series(instrument, kind, unit))

    def test_an_undeclared_series_no_alert_reads_still_fails(self) -> None:
        root = self.root_with('.AddMeter("MassTransit")\n')

        failures = repo_gate._metrics_are_vouched_for(["messaging_masstransit_invented_total"], root, root)

        self.assertTrue(failures)

    def test_an_alert_vouches_for_the_series_it_reads(self) -> None:
        root = self.root_with('.AddMeter("MassTransit")\n')

        for metric in ("http_server_request_duration_seconds_count", "outbox_pending_count"):
            with self.subTest(metric=metric):
                failures = repo_gate._metrics_are_vouched_for([metric], root, root)

                self.assertEqual(failures, [])

    def test_a_near_spelling_of_an_alerts_series_is_not_vouched_for(self) -> None:
        """A truncated or re-suffixed name is a series Prometheus may not hold,
        so it rolls every canary back however much of an alert's name it
        spells; a gauge's _count is its whole name, not a histogram's."""
        root = self.root_with('.AddMeter("MassTransit")\n')
        for metric in (
            "http_server_request_duration_bucket",
            "http_server_request_duration_seconds_co_bucket",
            "http_server_request_bucket",
            "http_server_request_duration_seconds_bucket",
            "outbox_pending",
            "outbox_pending_count_total",
            "outbox_pending_sum",
        ):
            with self.subTest(metric=metric):
                failures = repo_gate._metrics_are_vouched_for([metric], root, root)

                self.assertTrue(failures)

    def test_a_series_named_outside_an_expression_is_not_vouched_for(self) -> None:
        """A comment, an alert's name or an annotation reads no series."""
        alerts = (
            "  # http_server_request_duration_seconds_count is the HTTP histogram\n"
            "  - alert: http_server_request_duration_seconds_count\n"
            "    expr: |\n"
            "      # http_server_request_duration_seconds_count\n"
            "      up == 0\n"
            "    for: 5m\n"
            "    annotations:\n"
            "      summary: http_server_request_duration_seconds_count is high\n"
        )
        root = self.root_with('.AddMeter("MassTransit")\n', alerts)

        failures = repo_gate._metrics_are_vouched_for(["http_server_request_duration_seconds_count"], root, root)

        self.assertTrue(failures)


class VerifiedVersionTests(unittest.TestCase):
    """The MassTransit pin against the version the series table was read from."""

    def root_with(self, version: str) -> Path:
        tmp = Path(tempfile.mkdtemp())
        (tmp / "Directory.Packages.props").write_text(
            f'<Project>\n  <ItemGroup>\n    <PackageVersion Include="MassTransit" '
            f'Version="{version}" />\n  </ItemGroup>\n</Project>\n',
            encoding="utf-8",
        )
        return tmp

    def test_every_verified_version_passes(self) -> None:
        for version in repo_gate.MASSTRANSIT_VERIFIED:
            with self.subTest(version=version):
                root = self.root_with(version)

                self.assertEqual(repo_gate._masstransit_pin_is_verified(root), [])

    def test_an_upgrade_fails_until_the_table_is_reverified(self) -> None:
        """An upgrade can rename or re-unit an instrument, and every
        consume-judged rung would then read an absent series."""
        root = self.root_with("99.0.0")

        failures = repo_gate._masstransit_pin_is_verified(root)

        self.assertTrue(
            any("99.0.0" in f and all(v in f for v in repo_gate.MASSTRANSIT_VERIFIED)
                for f in failures),
            failures)

    def test_a_missing_pin_fails(self) -> None:
        tmp = Path(tempfile.mkdtemp())
        (tmp / "Directory.Packages.props").write_text("<Project />\n", encoding="utf-8")

        self.assertTrue(repo_gate._masstransit_pin_is_verified(tmp))

    def test_the_real_repository_passes(self) -> None:
        self.assertEqual(repo_gate._masstransit_pin_is_verified(descriptor_model.ROOT), [])

    def test_the_pin_is_a_declared_input(self) -> None:
        """So deploy.yml's triggers run the gate when the pin moves."""
        self.assertIn("Directory.Packages.props", repo_gate.SOURCE_INPUTS)


class LadderTests(unittest.TestCase):
    """Check 1 reports a malformed step as a failure, never as a traceback."""

    def test_a_step_without_an_integer_weight_is_a_failure_not_a_type_error(self) -> None:
        for bad in ({"dwellMinutes": 10}, {"weight": "5", "dwellMinutes": 10}, {"weight": True, "dwellMinutes": 10}, 5):
            with self.subTest(step=bad):
                plan = descriptor_model.load_plan()
                plan["steps"] = [bad, *plan["steps"][1:]]

                failures = repo_gate.check(plan)

                self.assertTrue(any("integer weight" in f for f in failures), failures)

    def test_the_shipped_ladder_passes_check_1(self) -> None:
        failures = repo_gate.check(descriptor_model.load_plan())

        self.assertFalse(any("weight" in f or "dwell" in f for f in failures), failures)

    def test_a_weight_outside_1_to_100_is_a_failure(self) -> None:
        for weight in (0, -5, 101):
            with self.subTest(weight=weight):
                plan = descriptor_model.load_plan()
                plan["steps"] = [{"weight": weight, "dwellMinutes": 10}, *plan["steps"][1:]]

                failures = repo_gate.check(plan)

                self.assertTrue(any("percentage from 1 to 100" in f for f in failures), failures)

    def test_required_refuses_a_zero_weight_rather_than_dividing_by_it(self) -> None:
        with self.assertRaises(descriptor_model.PlanError):
            analysis.required_stable(0, 0)
        with self.assertRaises(descriptor_model.PlanError):
            analysis.required_stable(5, -5)

    def test_a_dwell_with_no_whole_minute_after_the_warm_up_is_a_failure(self) -> None:
        for dwell in (0, 1, 2, 0.5, -10, "10", True, None):
            with self.subTest(dwell=dwell):
                plan = descriptor_model.load_plan()
                plan["steps"] = [{"weight": 5, "dwellMinutes": dwell}, *plan["steps"][1:]]

                failures = repo_gate.check(plan)

                self.assertTrue(any("whole number of minutes above" in f for f in failures), failures)

    def test_dwells_the_rollout_job_cannot_outlast_are_a_failure(self) -> None:
        plan = descriptor_model.load_plan()
        plan["steps"] = [
            {"weight": 5, "dwellMinutes": 100},
            {"weight": 50, "dwellMinutes": 50},
            {"weight": 100, "dwellMinutes": 0}]

        failures = repo_gate.check(plan)

        self.assertTrue(any("dwells 150 minutes" in f and "cancelled at 150" in f for f in failures), failures)

    def test_dwells_that_fit_alone_but_not_beside_the_upgrades_are_a_failure(self) -> None:
        """Three 40-minute dwells fit the 150-minute cap alone, not beside four 20-minute upgrades."""
        plan = descriptor_model.load_plan()
        plan["steps"] = [
            {"weight": 5, "dwellMinutes": 40},
            {"weight": 25, "dwellMinutes": 40},
            {"weight": 50, "dwellMinutes": 40},
            {"weight": 100, "dwellMinutes": 0}]

        failures = repo_gate.check(plan)

        self.assertTrue(any("dwells 120 minutes" in f and "200 in all" in f for f in failures), failures)

    def test_the_rollout_job_s_timeout_is_read_and_its_absence_refused(self) -> None:
        """The gate's own subject: a pattern that found nothing would bound nothing."""
        self.assertEqual([], repo_gate._rollout_outlasts_the_dwells(30, 4))
        path = Path(tempfile.mkdtemp()) / "deploy.yml"
        path.write_text("jobs:\n  rollout:\n    runs-on: x\n  other:\n    timeout-minutes: 500\n", encoding="utf-8")

        failures = repo_gate._rollout_outlasts_the_dwells(30, 4, path)

        self.assertEqual(1, len(failures), failures)
        self.assertIn("states no timeout-minutes", failures[0])

    def test_the_timeout_reader_is_linear_over_blank_indented_lines(self) -> None:
        """A pattern with two ways to read `    \\n` backtracks exponentially before it fails."""
        path = Path(tempfile.mkdtemp()) / "deploy.yml"
        path.write_text("jobs:\n  rollout:\n" + "    \n" * 5000 + "  other:\n", encoding="utf-8")

        failures = repo_gate._rollout_outlasts_the_dwells(30, 4, path)

        self.assertIn("states no timeout-minutes", failures[0])

    @staticmethod
    def _climb(*upgrades: str) -> Path:
        """A rollout job capped at 150 whose climb step runs `plan` and each upgrade given."""
        runs = "".join(f"            {upgrade}\n" for upgrade in upgrades)
        path = Path(tempfile.mkdtemp()) / "deploy.yml"
        path.write_text(
            "jobs:\n  rollout:\n    timeout-minutes: 150\n    steps:\n      - name: Climb the ladder\n"
            "        run: |\n            PLAN=$(python deploy/canary/canary.py plan --step 0)\n" + runs,
            encoding="utf-8")
        return path

    def test_each_climb_upgrade_s_timeout_is_read_and_the_longest_counted(self) -> None:
        """The gate's own subject: the `--timeout` each upgrade passes, in each spelling check 1 reads."""
        for timeout, minutes in (("20m", 20), ("1h", 60), ("1h30m", 90), ("90s", 2), ('"25m"', 25)):
            with self.subTest(timeout=timeout):
                path = self._climb("helm upgrade a --timeout 1m", f"helm upgrade b --wait --timeout {timeout}")

                failures = repo_gate._rollout_outlasts_the_dwells(150 - 4 * minutes, 4, path)

                self.assertTrue(any(f"may take {minutes} each" in f for f in failures), failures)
                self.assertEqual([], repo_gate._rollout_outlasts_the_dwells(149 - 4 * minutes, 4, path))

    def test_the_longest_climb_timeout_counts_wherever_it_stands(self) -> None:
        """deploy.yml's promotion upgrade comes before the canary's, so the longest is not always the last."""
        path = self._climb("helm upgrade a --timeout 30m", "helm upgrade b --timeout 1m")

        failures = repo_gate._rollout_outlasts_the_dwells(30, 4, path)

        self.assertTrue(any("may take 30 each" in f for f in failures), failures)

    def test_a_climb_upgrade_with_no_readable_timeout_is_a_failure(self) -> None:
        for upgrade in ("helm upgrade a --wait", "helm upgrade a --timeout 20", "helm upgrade a --timeout 1d"):
            with self.subTest(upgrade=upgrade):
                failures = repo_gate._rollout_outlasts_the_dwells(30, 4, self._climb(upgrade))

                self.assertEqual(1, len(failures), failures)
                self.assertIn("passes no `--timeout`", failures[0])

    def test_a_climb_with_no_upgrade_is_a_failure(self) -> None:
        failures = repo_gate._rollout_outlasts_the_dwells(30, 4, self._climb())

        self.assertEqual(1, len(failures), failures)
        self.assertIn("runs no `helm upgrade`", failures[0])

    def test_null_steps_are_a_failure_not_a_type_error(self) -> None:
        plan = descriptor_model.load_plan()
        plan["steps"] = None

        failures = repo_gate.check(plan)

        self.assertTrue(any("steps is empty" in f for f in failures), failures)

    def test_a_missing_or_zeroing_overshoot_is_a_failure(self) -> None:
        for tolerance, needle in (
            (None, "not an integer"),
            ({}, "not an integer"),
            ({"weightOvershootPoints": "0"}, "not an integer"),
            ({"weightOvershootPoints": False}, "not an integer"),
            ({"weightOvershootPoints": -5}, "the 5% step plus"),
            ({"weightOvershootPoints": -100}, "the 50% step plus"),
        ):
            with self.subTest(tolerance=tolerance):
                plan = descriptor_model.load_plan()
                plan["tolerance"] = tolerance

                failures = repo_gate.check(plan)

                self.assertTrue(any(needle in f for f in failures), failures)
                self.assertFalse(any("the 100% step plus" in f for f in failures), failures)


class DescriptorTypeTests(unittest.TestCase):
    """A descriptor field of the wrong JSON type is a failure, never a traceback."""

    def test_a_field_of_the_wrong_type_is_a_failure_not_a_type_error(self) -> None:
        for key, bad in (("serviceName", ["Ordering.Api"]), ("chart", 7), ("signals", [["http"]]), ("signals", "http")):
            with self.subTest(key=key, value=bad):
                plan = descriptor_model.load_plan()
                name = sorted(descriptor_model.entries(plan["workloads"]))[0]
                plan["workloads"][name][key] = bad

                failures = repo_gate.check(plan)

                self.assertTrue(any(f.startswith(f"workloads.{name}.{key} is ") for f in failures), failures)

    def test_a_descriptor_that_is_not_an_object_is_a_failure(self) -> None:
        plan = descriptor_model.load_plan()
        plan["workloads"]["broken"] = ["not", "an", "object"]

        self.assertIn(
            "workloads.broken is ['not', 'an', 'object'], which is not a JSON object",
            repo_gate.check(plan))

    def test_the_shipped_descriptors_pass(self) -> None:
        self.assertEqual(repo_gate._descriptor_types(descriptor_model.load_plan()["workloads"]), [])


class MinimumRequestsTests(unittest.TestCase):
    """canary.json states minimumRequests as 1/errorRate; the gate holds it to that."""

    def shipped(self) -> dict:
        return dict(descriptor_model.entries(descriptor_model.load_plan()["thresholds"]))

    def test_the_shipped_plan_expresses_its_error_rate(self) -> None:
        self.assertEqual(repo_gate._minimum_requests_express_the_error_rate(self.shipped()), [])

    def test_a_retuned_error_rate_with_the_old_minimum_fails(self) -> None:
        thresholds = self.shipped() | {"errorRate": 0.005}

        failures = repo_gate._minimum_requests_express_the_error_rate(thresholds)

        self.assertTrue(any("minimumRequests" in f and "200" in f for f in failures), failures)

    def test_a_minimum_one_short_of_the_rate_fails_and_the_rate_itself_passes(self) -> None:
        short = self.shipped() | {"minimumRequests": 99}

        self.assertTrue(repo_gate._minimum_requests_express_the_error_rate(short))
        self.assertEqual(
            repo_gate._minimum_requests_express_the_error_rate(self.shipped() | {"minimumRequests": 100}),
            [])

    def test_a_value_that_is_not_a_number_fails_rather_than_passes(self) -> None:
        # errorRate 1 makes True arithmetically enough, so only the bool guard refuses it.
        for bad in (True, "100", None):
            with self.subTest(minimum=bad):
                thresholds = self.shipped() | {"errorRate": 1, "minimumRequests": bad}

                self.assertTrue(repo_gate._minimum_requests_express_the_error_rate(thresholds))

    def test_a_value_that_is_not_finite_fails_rather_than_passes(self) -> None:
        for name in ("errorRate", "minimumRequests"):
            for bad in (float("nan"), float("inf")):
                with self.subTest(name=name, value=bad):
                    thresholds = self.shipped() | {name: bad}

                    failures = repo_gate._minimum_requests_express_the_error_rate(thresholds)

                    self.assertTrue(any(name in f and "finite" in f for f in failures), failures)

    def test_check_runs_it(self) -> None:
        plan = descriptor_model.load_plan()
        plan["thresholds"] = dict(plan["thresholds"]) | {"minimumRequests": 50}

        self.assertTrue(any("minimumRequests is 50" in f for f in repo_gate.check(plan)))


class RelativeThresholdTests(unittest.TestCase):
    """Check 2: the floors and the factor analyse() reads after the dwell are numbers, the factor positive."""

    def shipped(self) -> dict:
        return dict(descriptor_model.entries(descriptor_model.load_plan()["thresholds"]))

    def test_the_shipped_plan_passes(self) -> None:
        self.assertEqual(repo_gate._relative_thresholds_are_numbers(self.shipped()), [])

    def test_a_value_that_is_not_a_number_fails(self) -> None:
        # True compares as 1.0, a floor no error rate reaches, so its relative check would be switched off.
        for key in ("errorRateFloor", "latencyP99FloorSeconds", "regressionFactor"):
            for bad in (True, "0.01", None, float("inf"), float("nan")):
                with self.subTest(key=key, value=bad):
                    failures = repo_gate._relative_thresholds_are_numbers(self.shipped() | {key: bad})

                    self.assertEqual(failures, [f"thresholds.{key} is {bad!r}, which is not a finite number"])

    def test_a_factor_that_is_not_positive_fails(self) -> None:
        for bad in (0, -1.5):
            with self.subTest(factor=bad):
                failures = repo_gate._relative_thresholds_are_numbers(self.shipped() | {"regressionFactor": bad})

                self.assertEqual(len(failures), 1)
                self.assertIn("regressionFactor", failures[0])

    def test_check_runs_it(self) -> None:
        plan = descriptor_model.load_plan()
        plan["thresholds"] = dict(plan["thresholds"]) | {"errorRateFloor": "0.01"}

        self.assertIn("thresholds.errorRateFloor is '0.01', which is not a finite number", repo_gate.check(plan))


class AlertThresholdTests(unittest.TestCase):
    """Check 3: the canary's thresholds against the alerts that page. The error
    rate is split across two rules, so a retune of either alone must turn it red."""

    THRESHOLDS = {"errorRate": 0.01, "latencyP99Seconds": 1}

    @staticmethod
    def root_with(gateway: str = "0.01", service: str = "0.01", latency: str = "1") -> Path:
        def rule(name: str, threshold: str) -> str:
            return f"      - alert: {name}\n        expr: |\n          x\n          > {threshold}\n        for: 5m\n"

        tmp = Path(tempfile.mkdtemp())
        alerts = tmp / "deploy" / "observability" / "alerts"
        alerts.mkdir(parents=True)
        (alerts / "platform-alerts.yaml").write_text(
            rule("ErrorRateGateway", gateway) + rule("ErrorRateService", service)
            + rule("Latency", latency),
            encoding="utf-8")
        return tmp

    def test_agreeing_rules_pass(self) -> None:
        self.assertEqual(repo_gate._thresholds_match_alerts(self.THRESHOLDS, self.root_with()), [])

    def test_a_retuned_gateway_rule_alone_fails(self) -> None:
        failures = repo_gate._thresholds_match_alerts(self.THRESHOLDS, self.root_with(gateway="0.005"))

        self.assertTrue(any("errorRate" in f and "0.005" in f for f in failures), failures)

    def test_a_retuned_service_rule_alone_fails(self) -> None:
        failures = repo_gate._thresholds_match_alerts(self.THRESHOLDS, self.root_with(service="0.02"))

        self.assertTrue(any("errorRate" in f and "0.02" in f for f in failures), failures)

    def test_a_missing_gateway_rule_fails_rather_than_passes(self) -> None:
        root = self.root_with()
        rules = root / "deploy" / "observability" / "alerts" / "platform-alerts.yaml"
        rules.write_text(rules.read_text(encoding="utf-8").replace("ErrorRateGateway", "Renamed"), encoding="utf-8")

        failures = repo_gate._thresholds_match_alerts(self.THRESHOLDS, root)

        self.assertTrue(any("ErrorRateGateway" in f for f in failures), failures)

    def test_the_real_repository_agrees(self) -> None:
        plan = descriptor_model.load_plan()
        thresholds = descriptor_model.entries(plan["thresholds"])

        self.assertEqual(repo_gate._thresholds_match_alerts(thresholds, descriptor_model.ROOT), [])


class AlertMatcherTests(unittest.TestCase):
    """Check 3: what fails and what is timed is the same in the canary, in the alerts and in Common.Web."""

    RULES = "deploy/observability/alerts/platform-alerts.yaml"
    TAGS = "src/BuildingBlocks/Common.Web/RequestMetricTags.cs"

    def failures_with(self, path: str, old: str, new: str, count: int = -1) -> list[str]:
        """The gate over this repository's two files and a host's probe routes, `old` replaced in the one at `path`."""
        root = Path(tempfile.mkdtemp())
        for name in (self.RULES, self.TAGS):
            text = (descriptor_model.ROOT / name).read_text(encoding="utf-8")
            if name == path:
                self.assertIn(old, text)
                text = text.replace(old, new, count)
            (root / name).parent.mkdir(parents=True)
            (root / name).write_text(text, encoding="utf-8")
        routes = sorted(csharp_sources.health_routes(descriptor_model.ROOT))
        host = root / "src" / "Host" / "Program.cs"
        host.parent.mkdir(parents=True)
        host.write_text("".join(f'app.MapHealthChecks("{route}");\n' for route in routes), encoding="utf-8")
        return repo_gate._matchers_match_alerts(root)

    def test_the_real_repository_agrees(self) -> None:
        self.assertEqual(repo_gate._matchers_match_alerts(descriptor_model.ROOT), [])

    def test_an_alert_that_drops_a_grpc_status_fails(self) -> None:
        failures = self.failures_with(self.RULES, "2|4|12|13|14|15", "2|13", count=1)

        self.assertEqual(len(failures), 1, failures)
        self.assertIn("ErrorRateGateway", failures[0])

    def test_a_latency_alert_that_times_the_streams_fails(self) -> None:
        failures = self.failures_with(self.RULES, 'http_response_streamed!="true", ', "")

        self.assertEqual(len(failures), 1, failures)
        self.assertIn("Latency", failures[0])

    def test_an_alert_that_counts_the_probes_fails(self) -> None:
        exclusion = f'http_route!~"{csharp_sources.probe_exclusion(descriptor_model.ROOT)}"'
        for spelled, alert in (
            (f'service_name="Gateway.Api", {exclusion}', "ErrorRateGateway"),
            (f'service_name!="Gateway.Api", {exclusion}', "ErrorRateService"),
            (f'http_response_streamed!="true", {exclusion}', "Latency")
        ):
            with self.subTest(alert=alert):
                failures = self.failures_with(self.RULES, spelled, spelled.split(",")[0], count=1)

                self.assertEqual(len(failures), 1, failures)
                self.assertIn(alert, failures[0])

    def test_matchers_in_another_order_agree(self) -> None:
        self.assertEqual(
            repo_gate._request_matchers('service_name="A", b!="2", a=~"1|2"'),
            repo_gate._request_matchers('a=~"1|2",b!="2", le="1"'))

    def test_routes_no_scan_finds_fail(self) -> None:
        with mock.patch.object(repo_gate, "probe_exclusion", side_effect=descriptor_model.PlanError("no route")):
            failures = repo_gate._matchers_match_alerts(descriptor_model.ROOT)

        self.assertEqual(len(failures), 1, failures)
        self.assertIn("no route", failures[0])

    def test_a_missing_alert_fails(self) -> None:
        failures = self.failures_with(self.RULES, "alert: ErrorRateService", "alert: Renamed")

        self.assertTrue(any("ErrorRateService" in failure for failure in failures), failures)

    def test_a_renamed_tag_fails(self) -> None:
        for tag, label in (
            ("rpc.grpc.status_code", "rpc_grpc_status_code"),
            ("http.response.streamed", "http_response_streamed")
        ):
            with self.subTest(tag=tag):
                failures = self.failures_with(self.TAGS, tag, "renamed")

                self.assertEqual(len(failures), 1, failures)
                self.assertIn(label, failures[0])

    def test_check_runs_it(self) -> None:
        with mock.patch.object(repo_gate, "_matchers_match_alerts", return_value=["held"]):
            self.assertIn("held", repo_gate.check(descriptor_model.load_plan()))


class SourceInputTests(unittest.TestCase):
    """TRIGGER_PATHS (SOURCE_INPUTS, deploy/canary and the workflow's own path)
    against the reads it claims to enumerate. SOURCE_INPUTS once omitted
    `deploy/observability` and check 7 stayed green, since **a gate cannot see
    a read it was never told about.**
    """

    # A join off a tree root: `root / "deploy" / "observability"`, `ROOT / NAME`,
    # `root / entry["source"]`. Spaces are optional only before a quote, so
    # prose such as `deploy/helm` is not a join.
    OPERAND = r'''(?:"[^"\n]*"|'[^'\n]*'|[A-Za-z_]\w*(?:\[[^\]\n]*\])?)'''
    BASE = r'[A-Za-z_]\w*(?:\((?:[^()\n]|\([^()\n]*\))*\)|\[[^\]\n]*\]|\.\w+)*'
    JOIN = re.compile(
        rf'(?<![\w.])({BASE})((?:(?:\s+/\s+|\s*/\s*(?=["\']))' + OPERAND + r')+)')
    SEGMENT = re.compile(r'(?:\s+/\s+|\s*/\s*(?=["\']))(' + OPERAND + ')')
    CONSTANT = re.compile(r'(?m)^([A-Z_][A-Z0-9_]*)\s*=\s*"([^"\n]*)"\s*$')

    TREE_ROOTS = {"root", "ROOT", "source"}
    # Bases below a path the declared list already covers: CANARY is
    # deploy/canary, which deploy.yml watches whole, and csproj.parent is a
    # project directory under src.
    RELATIVE_BASES = {"CANARY", "csproj.parent"}
    # A base that is an expression, and the repository path it stands for.
    EXPRESSION_BASES = {"Path(__file__).resolve().parents[1]": "deploy"}
    # A first operand the scan cannot resolve, and the declared entry that
    # covers every value it can take.
    DYNAMIC_READS = {'entry["source"]': "src"}

    @classmethod
    def reads_in(cls, text: str) -> tuple[set[str], set[str], set[str]]:
        """The paths read off a tree root, the first operands that cannot be
        resolved, and the bases joining a literal that are not known. Constants
        are the module-level string assignments in `text`, so
        `ROOT / WORKFLOW_PATH` reads what WORKFLOW_PATH holds."""
        constants = dict(cls.CONSTANT.findall(text))
        paths: set[str] = set()
        dynamic: set[str] = set()
        unknown: set[str] = set()
        for base, chain in cls.JOIN.findall(text):
            operands = cls.SEGMENT.findall(chain)
            if base not in cls.TREE_ROOTS and base not in cls.EXPRESSION_BASES:
                if base not in cls.RELATIVE_BASES and any(o[0] in "\"'" for o in operands):
                    unknown.add(base)
                continue
            segments = [cls.EXPRESSION_BASES[base]] if base in cls.EXPRESSION_BASES else []
            for operand in operands:
                if operand[0] in "\"'":
                    segments.append(operand[1:-1])
                elif operand in constants:
                    segments.append(constants[operand])
                else:
                    if not segments:
                        dynamic.add(operand)
                    break
            if segments:
                paths.add("/".join(segments))
        return paths, dynamic, unknown

    def script_modules(self) -> list[Path]:
        """Every module the command line is made of: `canary.py` and what it imports.

        Globbed rather than listed, so a module added beside them is read
        without anyone remembering to name it here."""
        return sorted(
            path for path in Path(repo_gate.__file__).parent.glob("*.py")
            if not path.name.startswith("test_")
            and path.name not in {"canary_testing.py", "read_prometheus.py"}
        )

    def scan(self) -> tuple[set[str], set[str], set[str]]:
        source = "\n".join(path.read_text(encoding="utf-8") for path in self.script_modules())
        return self.reads_in(source)

    def test_the_scan_reads_every_module_of_the_script(self) -> None:
        """The subject, before the reads: the files the scan opens. A glob that
        found only `canary.py` would see none of the reads the split moved."""
        names = {path.name for path in self.script_modules()}
        self.assertLessEqual({"canary.py", "repo_gate.py", "analysis.py", "csharp_sources.py"}, names)

    def test_the_scan_finds_the_reads_it_is_checking(self) -> None:
        """The subject, before the assertion. A scan that matched nothing would
        pass the test below against any list at all, so each spelling the
        modules use is named: a plain segment, a capitalised file with a dot,
        a constant, and a subscript."""
        paths, dynamic, _ = self.scan()
        for expected in (
            "src",
            "deploy/helm",
            "deploy/observability",
            "Directory.Packages.props",
            repo_gate.WORKFLOW_PATH,
            "deploy/helm/smoke.sh"
        ):
            with self.subTest(expected=expected):
                self.assertTrue(any(p == expected or p.startswith(f"{expected}/") for p in paths), paths)
        self.assertIn('entry["source"]', dynamic)

    def test_the_scan_sees_every_spelling_of_a_read(self) -> None:
        text = "\n".join([
            'NAME = "Directory.Build.props"',
            'a = ROOT / NAME',
            'b = root / "docs"',
            'c = source/"deploy"/"Helm"/chart',
            'd = root / entry["x"]',
            'e = repo / "docs"',
            'f = CANARY / "canary.json"',
            'g = 100 * canary / (stable + canary)',
            'h = "deploy/helm is prose"',
            'i = Path(__file__).resolve().parents[1] / "workflow_paths"',
            'j = Path(__file__).resolve().parents[2] / "docs" / "x.md"',
            'k = Path(os.path.dirname(__file__)) / "docs"',
        ])

        paths, dynamic, unknown = self.reads_in(text)

        self.assertEqual(paths, {"Directory.Build.props", "docs", "deploy/Helm", "deploy/workflow_paths"})
        self.assertEqual(dynamic, {'entry["x"]'})
        self.assertEqual(
            unknown,
            {"repo", "Path(__file__).resolve().parents[2]", "Path(os.path.dirname(__file__))"})

    def test_every_path_the_script_reads_is_declared(self) -> None:
        paths, _, _ = self.scan()
        for path in sorted(paths):
            with self.subTest(path=path):
                self.assertTrue(
                    any(path == entry or path.startswith(f"{entry}/")
                        for entry in repo_gate.TRIGGER_PATHS),
                    f"canary.py opens {path!r} and neither SOURCE_INPUTS nor the workflow path declares it, "
                    f"so deploy.yml's triggers do not watch it: {repo_gate.TRIGGER_PATHS}",
                )

    def test_every_read_the_scan_cannot_resolve_is_accounted_for(self) -> None:
        """A first operand that is not a literal or a constant, and a join off
        a base this test does not know, are each a read the declared list was
        never held against."""
        _, dynamic, unknown = self.scan()
        self.assertEqual(unknown, set(), "name the base in TREE_ROOTS or RELATIVE_BASES")
        for operand in sorted(dynamic):
            with self.subTest(operand=operand):
                covered = self.DYNAMIC_READS.get(operand)
                self.assertIn(covered, repo_gate.SOURCE_INPUTS, f"{operand} is read unresolved")


class ImageSourceTests(unittest.TestCase):
    """The facts that describe the image are read from the tree given."""

    @staticmethod
    def _tree(route: str) -> Path:
        return service_tree({"Svc.Api/Health.cs": f'app.MapHealthChecks("{route}");\n'})

    def test_the_exclusion_is_the_given_trees_routes(self) -> None:
        self.assertEqual("/healthz/live", csharp_sources.probe_exclusion(self._tree("/healthz/live")))

    def test_two_revisions_give_two_exclusions(self) -> None:
        """ADR-050's defect in one assertion. The same code over two trees
        produces two different exclusions, so which tree it reads decides
        which requests the rung counts as traffic."""
        self.assertNotEqual(
            csharp_sources.probe_exclusion(self._tree("/healthz/live")),
            csharp_sources.probe_exclusion(self._tree("/health/live")),
        )

    def test_the_queries_carry_the_given_trees_exclusion(self) -> None:
        """Through `queries`, because that is the call read_prometheus makes
        and an exclusion nothing interpolates is not applied to anything."""
        self.assertIn(
            "/health/live",
            analysis.queries("http", self._tree("/health/live"))["errorRate"],
        )

    def test_check_reads_the_rolled_workloads_hosts_from_the_source(self) -> None:
        """Check 4 asks whether each serviceName is an entry assembly. Of the
        image, for the workload being rolled: one renamed in the image and not
        in the checkout selects no series, and an absent series promotes
        nothing and rolls every rung back."""
        failures = repo_gate.check(
            descriptor_model.load_plan(),
            source=self._tree("/healthz/live"),
            workload="catalog-api")

        self.assertEqual(
            ["catalog-api"],
            [f.split(".")[1].split(".serviceName")[0]
             for f in failures if "not an entry assembly" in f])

    def test_the_other_workloads_are_not_judged_against_this_image(self) -> None:
        """A tag names one workload's image. CI builds an image only for a
        service a commit changed, so an Ordering image legitimately predates a
        Catalog-only change — and judging Catalog's plan entry against it
        would refuse a rollout that is fine."""
        failures = repo_gate.check(
            descriptor_model.load_plan(),
            source=self._tree("/healthz/live"),
            workload="ordering-api")

        self.assertEqual([], [f for f in failures if "catalog-api" in f], failures)

    def test_a_source_without_a_workload_is_refused(self) -> None:
        """Because the alternative is one image's revision answering for every
        workload, which is the defect rather than a stricter reading of it."""
        failures = repo_gate.check(descriptor_model.load_plan(), source=self._tree("/healthz/live"))

        self.assertTrue(any("not a workload in this plan" in f for f in failures), failures)

    def test_a_source_for_an_unknown_workload_is_refused(self) -> None:
        """A name no key matches scopes nothing: every tree would come from
        the checkout and the image would answer for none of them, which is
        the scoping absent rather than refused."""
        for name in ("", "catalog", "catalog-api "):
            with self.subTest(workload=name):
                failures = repo_gate.check(
                    descriptor_model.load_plan(),
                    source=self._tree("/healthz/live"),
                    workload=name)

                self.assertTrue(
                    any("not a workload in this plan" in f for f in failures),
                    failures)

    def test_an_http_only_workload_is_not_held_to_message_series(self) -> None:
        """series_read() spans every signal the plan defines, so holding one
        image to all of them refuses a gateway image for lacking a MassTransit
        meter it has no reason to carry. The tree registers a meter, because
        one with no registration file at all fails check 5 for being
        unreadable and would answer this question without scoping anything."""
        tree = self._tree("/healthz/live")
        web = tree / "src" / "BuildingBlocks" / "Common.Web"
        web.mkdir(parents=True)
        (web / "ObservabilityExtensions.cs").write_text('.AddMeter("Commerce.Messaging")\n', encoding="utf-8")

        failures = repo_gate.check(descriptor_model.load_plan(), source=tree, workload="gateway")

        self.assertEqual([], [f for f in failures if "MassTransit" in f], failures)

    @classmethod
    def _building(cls, plan: dict) -> Path:
        """A tree whose one host is the assembly catalog-api names."""
        tree = cls._tree("/healthz/live")
        host = tree / "src" / "Services" / "Svc" / "Svc.Api"
        host.rename(host.with_name(plan["workloads"]["catalog-api"]["serviceName"]))
        for csproj in host.parent.glob("*/Svc.Api.csproj"):
            csproj.rename(csproj.with_name(f"{csproj.parent.name}.csproj"))
        return tree

    def test_the_installed_image_has_to_build_the_judged_assembly(self) -> None:
        """§13.2 takes service.name from each image's entry assembly, and
        the baseline is the installed image. One from before a rename emits
        the old label, so the baseline query matches nothing and a healthy
        release rolls back at every rung. Only one tree builds it each time,
        so the case shows which tree the check reads."""
        plan = descriptor_model.load_plan()

        for candidate, installed, refused in (
                (self._building(plan), self._tree("/healthz/live"), True),
                (self._tree("/healthz/live"), self._building(plan), False)):
            with self.subTest(installed_builds_it=not refused):
                failures = repo_gate.check(plan, source=candidate, workload="catalog-api", installed=installed)

                self.assertEqual(
                    refused,
                    any("installed release's image does not build" in f for f in failures),
                    failures)

    def test_the_installed_images_probe_routes_have_to_be_readable(self) -> None:
        """The baseline query excludes the installed image's routes, so one
        the scan cannot read counts its probes as traffic on that track."""
        plan = descriptor_model.load_plan()
        readable = self._tree("/healthz/live")
        unreadable = service_tree({"Svc.Api/Health.cs": "app.MapHealthChecks(Routes.Live);\n"})

        for workload, installed, refused in (
                ("catalog-api", unreadable, True),
                ("catalog-api", readable, False),
                ("notifications", unreadable, False)):
            with self.subTest(workload=workload, refused=refused):
                failures = repo_gate.check(plan, source=readable, workload=workload, installed=installed)

                self.assertEqual(refused, any(f.startswith("the installed release: ") for f in failures), failures)

    def test_check_reads_its_charts_from_the_root(self) -> None:
        """The other half of the split. The chart is installed from the
        checkout, so it is judged there — a source tree with no deploy/ at
        all raises nothing about charts."""
        failures = repo_gate.check(
            descriptor_model.load_plan(),
            source=self._tree("/healthz/live"),
            workload="catalog-api")

        self.assertEqual([], [f for f in failures if "not a chart under" in f])

    def test_the_default_source_is_the_checkout(self) -> None:
        """A pull request has no image and no tag, so `check` with one tree
        is the run the gate job makes."""
        self.assertEqual([], repo_gate.check(descriptor_model.load_plan()))


class TrackSourceTests(unittest.TestCase):
    """Each track's probe exclusion is scanned from its own image (ADR-050)."""

    @staticmethod
    def _tree(route: str) -> Path:
        return service_tree({"Svc.Api/Health.cs": f'app.MapHealthChecks("{route}");\n'})

    def _expressions(self, **trees) -> list[str]:
        """Every PromQL `read` emits, with the fetch replaced."""
        seen: list[str] = []
        original = read_prometheus.query
        read_prometheus.query = lambda _base, expression: seen.append(expression) or 1.0
        try:
            read_prometheus.read(
                "http://prometheus.invalid",
                "catalog-api",
                "10m",
                descriptor_model.load_plan(),
                **trees)
        finally:
            read_prometheus.query = original
        return seen

    def test_each_track_reads_the_routes_of_the_image_it_runs(self) -> None:
        """One exclusion for both tracks filters the stable track's probes
        by the candidate's routes, so a probe the stable image serves and
        the candidate does not is counted as its business traffic."""
        seen = self._expressions(candidate=self._tree("/healthz/live"), installed=self._tree("/health/ready"))

        canary_side = [e for e in seen if 'deployment_track="canary"' in e and "http_route" in e]
        stable_side = [e for e in seen if 'deployment_track="stable"' in e and "http_route" in e]

        self.assertTrue(canary_side and stable_side, seen)
        self.assertTrue(all("/healthz/live" in e for e in canary_side), canary_side)
        self.assertTrue(all("/health/ready" in e for e in stable_side), stable_side)
        self.assertFalse(any("/health/ready" in e for e in canary_side), canary_side)

    def test_an_absent_installed_tree_falls_back_to_the_candidate(self) -> None:
        """Stated rather than assumed: the gate path has one tree, and the
        rollout is held to supplying both by check 12."""
        seen = self._expressions(candidate=self._tree("/healthz/live"))

        self.assertTrue(all("/healthz/live" in e for e in seen if "http_route" in e), seen)

    def test_main_carries_both_trees_into_read(self) -> None:
        """Without this, dropping either argument from main() leaves every
        other test green and silently restores the checkout's routes."""
        seen: dict[str, Path] = {}

        def spy(_base, _workload, _window, _plan, candidate=None, installed=None):
            seen.update(candidate=candidate, installed=installed)
            return {}

        original_read, original_url = read_prometheus.read, os.environ.get("PROMETHEUS_URL")
        read_prometheus.read = spy
        os.environ["PROMETHEUS_URL"] = "http://prometheus.invalid"
        try:
            with tempfile.TemporaryDirectory() as out, contextlib.redirect_stdout(io.StringIO()):
                read_prometheus.main([
                    "read_prometheus.py",
                    "--workload",
                    "catalog-api",
                    "--window",
                    "10m",
                    "--source",
                    "candidate-tree",
                    "--installed-source",
                    "stable-tree",
                    "--out",
                    str(Path(out) / "readings.json"),
                ])
        finally:
            read_prometheus.read = original_read
            if original_url is None:
                del os.environ["PROMETHEUS_URL"]
            else:
                os.environ["PROMETHEUS_URL"] = original_url

        self.assertEqual(Path("candidate-tree"), seen["candidate"])
        self.assertEqual(Path("stable-tree"), seen["installed"])


class SecondReleaseTests(unittest.TestCase):
    """Check 4 for ADR-153's fields: off the ladder exactly under Recreate, and a service name of its own."""

    def _plan_with(self, change) -> dict:
        plan = json.loads(json.dumps(descriptor_model.load_plan()))
        change(plan["workloads"])
        return plan

    def test_the_shipped_descriptors_pass(self) -> None:
        workloads = descriptor_model.entries(descriptor_model.load_plan()["workloads"])
        for name, entry in workloads.items():
            with self.subTest(workload=name):
                self.assertEqual([], repo_gate._ladder_reads(name, entry, descriptor_model.ROOT))
                self.assertEqual([], repo_gate._telemetry_reads(name, entry, descriptor_model.ROOT))

    def test_the_regexes_read_the_assistant_chart_and_find_nothing_on_web_bff(self) -> None:
        """The gate's own subject: a pattern that matched nothing would pass every chart that states nothing."""
        root = descriptor_model.ROOT / "deploy" / "helm"
        assistant = (root / "web-bff-assistant" / "values.yaml").read_text(encoding="utf-8")
        main = (root / "web-bff" / "values.yaml").read_text(encoding="utf-8")

        self.assertEqual("Recreate", repo_gate.STRATEGY.search(assistant).group(1))
        self.assertEqual("Web.Bff.Assistant", repo_gate._chart_telemetry_name(assistant))
        self.assertIsNone(repo_gate.STRATEGY.search(main))
        self.assertIsNone(repo_gate._chart_telemetry_name(main))

    def test_a_telemetry_name_outside_the_observability_block_is_not_read(self) -> None:
        values = "other:\n  telemetryName: Wrong\nobservability:\n  # comment\n\n  telemetryName: Right\nnext:\n"

        self.assertEqual("Right", repo_gate._chart_telemetry_name(values))
        self.assertIsNone(repo_gate._chart_telemetry_name("observability:\n  otlp: x\nnext:\n  telemetryName: No\n"))

    def test_only_the_direct_child_of_observability_is_read_and_its_quotes_are_not_the_name(self) -> None:
        nested = "observability:\n  otlp:\n    telemetryName: Nested\nnext:\n"
        quoted = "observability:\n  telemetryName: \"Web.Bff.Assistant\"\n"
        single = "observability:\n  telemetryName: 'Web.Bff.Assistant'\n"

        self.assertIsNone(repo_gate._chart_telemetry_name(nested))
        self.assertEqual("Web.Bff.Assistant", repo_gate._chart_telemetry_name(quoted))
        self.assertEqual("Web.Bff.Assistant", repo_gate._chart_telemetry_name(single))

    def test_every_shipped_chart_states_its_hosts_service_name(self) -> None:
        """The gate's own subject for ADR-224: a pattern that read nothing would refuse every chart, not pass one."""
        workloads = descriptor_model.entries(descriptor_model.load_plan()["workloads"])
        for name, entry in workloads.items():
            with self.subTest(workload=name):
                values = repo_gate._chart_values(entry["chart"], descriptor_model.ROOT)

                self.assertEqual(entry["serviceName"], repo_gate._chart_service_name(values))

    def test_a_chart_whose_service_name_is_not_its_hosts_is_refused(self) -> None:
        entry = {"chart": "catalog", "serviceName": "Catalog.Api"}
        for values in (
            "observability:\n  serviceName: Ordering.Api\n",
            "observability:\n  otlp: x\n",
            "other:\n  serviceName: Catalog.Api\n"
        ):
            with self.subTest(values=values):
                with mock.patch.object(repo_gate, "_chart_values", return_value=values):
                    failures = repo_gate._telemetry_reads("catalog", entry, descriptor_model.ROOT)

                self.assertTrue(any("observability.serviceName" in f and "ADR-224" in f for f in failures), failures)

    def test_a_chart_whose_service_name_is_its_hosts_passes(self) -> None:
        entry = {"chart": "catalog", "serviceName": "Catalog.Api"}
        values = "observability:\n  otlpEndpoint: http://x:4317\n  serviceName: 'Catalog.Api'\nnext:\n"
        with mock.patch.object(repo_gate, "_chart_values", return_value=values):
            self.assertEqual([], repo_gate._telemetry_reads("catalog", entry, descriptor_model.ROOT))

    def test_a_quoted_recreate_is_recreate(self) -> None:
        entry = {"chart": "web-bff-assistant"}
        for stated in ('"Recreate"', "'Recreate'", '"Recreate"  # one pod'):
            with self.subTest(stated=stated):
                with mock.patch.object(repo_gate, "_chart_values", return_value=f"strategy: {stated}\n"):
                    failures = repo_gate._ladder_reads("x", entry, descriptor_model.ROOT)

                self.assertTrue(any("rolls under Recreate" in f for f in failures), failures)

    def test_a_release_off_the_ladder_without_an_argument_is_refused(self) -> None:
        for argued in ("", "  ", None, 1):
            with self.subTest(argued=argued):
                plan = self._plan_with(lambda w: w["web-bff-assistant"].__setitem__("offLadder", argued))

                failures = repo_gate.check(plan)

                self.assertTrue(any("offLadder" in f and "unargued" in f for f in failures), failures)

    def test_a_recreate_chart_on_the_ladder_is_refused(self) -> None:
        plan = self._plan_with(lambda w: w["web-bff-assistant"].pop("offLadder"))

        failures = repo_gate.check(plan)

        self.assertTrue(any("rolls under Recreate" in f for f in failures), failures)

    def test_a_release_off_the_ladder_whose_chart_rolls_updates_is_refused(self) -> None:
        plan = self._plan_with(lambda w: w["web-bff"].__setitem__("offLadder", "an argument"))

        failures = repo_gate.check(plan)

        self.assertTrue(any("workloads.web-bff is off the ladder" in f for f in failures), failures)

    def test_two_releases_reporting_one_service_name_are_refused(self) -> None:
        plan = self._plan_with(lambda w: w["web-bff-assistant"].pop("telemetryName"))

        failures = repo_gate.check(plan)

        self.assertTrue(any("report the service name 'Web.Bff'" in f for f in failures), failures)

    def test_a_telemetry_name_the_chart_does_not_set_is_refused(self) -> None:
        plan = self._plan_with(lambda w: w["web-bff-assistant"].__setitem__("telemetryName", "Web.Bff.Other"))

        failures = repo_gate.check(plan)

        self.assertTrue(any("observability.telemetryName is 'Web.Bff.Assistant'" in f for f in failures), failures)

    def test_a_telemetry_name_that_is_the_host_s_own_or_not_a_name_is_refused(self) -> None:
        for named, needle in (("Web.Bff", "repeats its serviceName"), ("web bff", "is not a service name")):
            with self.subTest(named=named):
                plan = self._plan_with(lambda w: w["web-bff-assistant"].__setitem__("telemetryName", named))

                failures = repo_gate.check(plan)

                self.assertTrue(any(needle in f for f in failures), failures)

    def test_read_prometheus_selects_the_release_by_its_own_name(self) -> None:
        plan = descriptor_model.load_plan()
        seen: list[str] = []
        original = read_prometheus.query
        try:
            read_prometheus.query = lambda _base, expression: seen.append(expression)
            read_prometheus.read("http://prometheus.invalid", "web-bff-assistant", "10m", plan)
        finally:
            read_prometheus.query = original

        self.assertTrue(seen)
        self.assertTrue(all("Web.Bff.Assistant" in expression for expression in seen), seen[:2])


if __name__ == "__main__":
    unittest.main()
