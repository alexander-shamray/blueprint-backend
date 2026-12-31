"""What a removed service takes out of the alerts, dashboards, runbooks and game days, in a made-up tree (ADR-448).

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import alert_files
from new_service import Names, ScaffoldError

RULE = """\
      # {alert}'s own comment.
      - alert: {alert}
        expr: |
          sum({metric}) > 0
        annotations:
          runbook_url: docs/runbooks/{runbook}.md
"""


def rule(alert: str, metric: str, runbook: str) -> str:
    return RULE.format(alert=alert, metric=metric, runbook=runbook)


def panel(number: int, kind: str, metric: str = "") -> str:
    targets = f',\n      "targets": [\n        {{ "expr": "sum({metric})" }}\n      ]' if metric else ""
    return f'    {{\n      "id": {number},\n      "type": "{kind}"{targets}\n    }}'


def dashboard(*panels: str) -> str:
    return '{\n  "panels": [\n' + ",\n".join(panels) + '\n  ],\n  "title": "Made up"\n}\n'


CASES = """\
tests:
  # Zulu's alone.
  - name: zulu
    promql_expr_test:
      - expr: ALERTS{alertname="ZuluRefused"}
        exp_samples: []

  - name: both
    input_series:
      - series: zulu_refused_total{service_name="Zulu.Api"}
        values: 1x5
      - series: yankee_refused_total{service_name="Yankee.Api"}
        values: 1x5
    promql_expr_test:
      - expr: ALERTS{alertname=~"ZuluRefused|YankeeRefused"}
        exp_samples: []
      - expr: ALERTS{alertname=~"ZuluRefused|ZuluLate"}
        exp_samples: []
      - expr: count by (alertname) (ALERTS{alertstate="firing"})
        exp_samples:
          - labels: '{alertname="ZuluRefused"}'
            value: 1
          - labels: '{alertname="YankeeRefused"}'
            value: 1
"""
CASES_LEFT = """\
tests:
  - name: both
    input_series:
      - series: yankee_refused_total{service_name="Yankee.Api"}
        values: 1x5
    promql_expr_test:
      - expr: ALERTS{alertname=~"YankeeRefused"}
        exp_samples: []
      - expr: count by (alertname) (ALERTS{alertstate="firing"})
        exp_samples:
          - labels: '{alertname="YankeeRefused"}'
            value: 1
"""
COVERAGE = '''\
"""Made up."""

NO_ZULU = "its gauge needs a Zulu"

NOT_ON_COMPOSE = {
    "zulu-late.md": NO_ZULU + ", and "
                    "a day",
    "yankee-refused.md": "no reason",
}
'''


class AlertFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for relative, text in {
            alert_files.GATE: 'LABEL_VALUES = {\n    ("zulu_refused", "why"): [\n        ("a", "b")],\n}\n',
            alert_files.LOADED:
                "groups:\n  - name: shared\n    rules:\n" + rule("ZuluRefused", "zulu_refused_total", "zulu-refused")
                + "\n" + rule("YankeeRefused", "yankee_refused_total", "yankee-refused")
                + "\n  - name: zulu\n    rules:\n" + rule("ZuluLate", "zulu_late_total", "zulu-late")
                + "\n" + rule("ZuluShared", "zulu_late_total", "yankee-refused"),
            alert_files.AWAITING:
                "groups:\n  - name: awaiting\n    rules:\n" + rule("ZuluOwed", "zulu_owed_seconds", "zulu-owed")
                + "\n" + rule("CacheOwed", "cache_owed_total", "cache-owed"),
            alert_files.CASES: CASES,
            alert_files.OWED_SIGNALS: "| `ZuluOwed` | a gauge |\n| `CacheOwed` | a counter |\n",
            f"{alert_files.DASHBOARDS}/a.json": dashboard(
                panel(1, "row"),
                panel(2, "stat", "yankee_refused_total"),
                panel(3, "stat", "zulu_late_total"),
                panel(4, "row"),
                panel(5, "stat", "zulu_refused_total")),
            f"{alert_files.RUNBOOKS}/README.md":
                "| [`zulu-late.md`](zulu-late.md) | x |\n| [a](cache-owed.md) | y |\n",
            f"{alert_files.RUNBOOKS}/yankee-refused.md": "See [`zulu-late.md`](zulu-late.md#why), not [b](README.md).\n",
            f"{alert_files.RUNBOOKS}/cache-owed.md": "Nothing.\n",
            f"{alert_files.RUNBOOKS}/zulu-refused.md": "Zulu.\n",
            f"{alert_files.RUNBOOKS}/zulu-late.md": "Zulu.\n",
            f"{alert_files.RUNBOOKS}/zulu-owed.md": "Zulu.\n",
            f"{alert_files.SCENARIOS}/zulu_refused.py": "",
            f"{alert_files.SCENARIOS}/yankee_refused.py": "",
            alert_files.COVERAGE: COVERAGE,
            alert_files.COVERAGE_SUITE: '        {\n            "zulu_refused",\n            "yankee_refused"}\n',
            "src/Services/Zulu/Metrics.cs":
                'm.CreateCounter<long>("zulu.refused");\nm.CreateCounter<long>("zulu.late");\n',
            "src/Services/Yankee/Metrics.cs": 'm.CreateCounter<long>("yankee.refused");\n',
        }.items():
            (self.root / relative).parent.mkdir(parents=True, exist_ok=True)
            (self.root / relative).write_text(text, encoding="utf-8", newline="")

    def cut(self) -> tuple[dict[str, str], list[str]]:
        return alert_files.without_alerts(self.root, Names("Zulu"), ["src/Services/Zulu"])

    def test_the_rules_only_the_service_could_raise_go_and_a_group_left_empty_with_them(self):
        edits, _ = self.cut()

        self.assertEqual(
            edits[alert_files.LOADED],
            "groups:\n  - name: shared\n    rules:\n" + rule("YankeeRefused", "yankee_refused_total", "yankee-refused"))
        self.assertEqual(
            edits[alert_files.AWAITING],
            "groups:\n  - name: awaiting\n    rules:\n" + rule("CacheOwed", "cache_owed_total", "cache-owed"))
        self.assertEqual(edits[alert_files.OWED_SIGNALS], "| `CacheOwed` | a counter |\n")

    def test_a_metric_another_source_still_publishes_keeps_its_alert(self):
        (self.root / "src/BuildingBlocks").mkdir()
        (self.root / "src/BuildingBlocks/M.cs").write_text('m.CreateCounter<long>("zulu.refused");\n', encoding="utf-8")

        edits, deleted = self.cut()

        self.assertIn("alert: ZuluRefused", edits[alert_files.LOADED])
        self.assertNotIn("alert: ZuluLate", edits[alert_files.LOADED])
        self.assertNotIn("docs/runbooks/zulu-refused.md", deleted)

    def test_a_promtool_case_loses_what_went_and_goes_when_it_expects_nothing_more(self):
        self.assertEqual(self.cut()[0][alert_files.CASES], CASES_LEFT)

    def test_a_panel_goes_and_a_row_only_with_every_panel_under_it(self):
        self.assertEqual(
            self.cut()[0][f"{alert_files.DASHBOARDS}/a.json"],
            dashboard(panel(1, "row"), panel(2, "stat", "yankee_refused_total")))

    def test_a_dashboard_written_another_way_is_refused(self):
        path = self.root / alert_files.DASHBOARDS / "a.json"
        path.write_text(json.dumps(json.loads(path.read_text(encoding="utf-8"))), encoding="utf-8")

        with self.assertRaisesRegex(ScaffoldError, "none can be cut"):
            self.cut()

    def test_a_runbook_goes_with_its_script_unless_an_alert_that_stays_names_it(self):
        edits, deleted = self.cut()

        self.assertEqual(
            deleted,
            [
                "docs/runbooks/zulu-late.md",
                "docs/runbooks/zulu-owed.md",
                "docs/runbooks/zulu-refused.md",
                "tools/game-day/scenarios/zulu_refused.py"])
        self.assertEqual(edits["docs/runbooks/README.md"], "| [a](cache-owed.md) | y |\n")
        self.assertEqual(edits["docs/runbooks/yankee-refused.md"], "See `zulu-late.md`, not [b](README.md).\n")
        self.assertEqual(
            edits[alert_files.COVERAGE],
            '"""Made up."""\n\nNOT_ON_COMPOSE = {\n    "yankee-refused.md": "no reason",\n}\n')
        self.assertEqual(edits[alert_files.COVERAGE_SUITE], '        {\n            "yankee_refused"}\n')

    def test_the_list_of_deleted_runbooks_keeps_what_an_earlier_removal_wrote(self):
        (self.root / alert_files.REMOVED).write_text("# old\nxray.md\n", encoding="utf-8")

        self.assertEqual(
            self.cut()[0][alert_files.REMOVED],
            alert_files.REMOVED_HEADING + "xray.md\nzulu-late.md\nzulu-owed.md\nzulu-refused.md\n")

    def test_crlf_stays(self):
        path = self.root / alert_files.LOADED
        path.write_bytes(path.read_bytes().replace(b"\n", b"\r\n"))

        self.assertNotRegex(self.cut()[0][alert_files.LOADED], r"(?<!\r)\n")

    def test_a_service_with_no_metric_of_its_own_and_a_tree_without_the_gate_change_nothing(self):
        self.assertEqual(alert_files.without_alerts(self.root, Names("Xray"), ["src/Services/Xray"]), ({}, []))
        (self.root / alert_files.GATE).unlink()
        self.assertEqual(self.cut(), ({}, []))


if __name__ == "__main__":
    unittest.main()
