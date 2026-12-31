"""What a removed service takes out of the charts, the canary's descriptors and the smoke run, in a made-up tree.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import chart_files
from new_service import Names, ScaffoldError


def descriptor(chart: str, source: str) -> str:
    return json.dumps({"chart": chart, "source": source})


def values(workload: str, *lists: str) -> str:
    return f"workload:\n  # the Service's name\n  name: {workload}\n\nnetworkPolicy:\n{''.join(lists)}  dns: {{}}\n"


def dependency(chart: str) -> str:
    return f"  - name: {chart}\n    version: 0.1.0\n    repository: file://../{chart}\n"


EDGE = values(
    "edge",
    "  egressTo:\n    - { workload: zulu-api, port: http }\n    - { workload: yankee, port: http }   # a hop\n")
YANKEE = values(
    "yankee",
    "  ingressFrom:\n    - { workload: edge, port: http }\n",
    "  egressTo:\n    - { workload: zulu-api, port: grpc }   # the one hop\n")
PARTS = """\
{{- /* zulu's part is zulu's. */}}
{{- define "commerce.parts.config" -}}
yankee
zulu
zuluish
{{- end -}}
{{- define "commerce.grantHolders" -}}
edge
zulu-worker
{{- end -}}
"""
TREE = {
    "deploy/canary/deployables/edge.json": descriptor("edge", "src/Edge"),
    "deploy/canary/deployables/yankee.json": descriptor("yankee", "src/Services/Yankee"),
    "deploy/canary/deployables/zulu-api.json": descriptor("zulu", "src/Services/Zulu"),
    "deploy/canary/deployables/zulu-worker.json": descriptor("zulu-worker", "src/Services/Zulu/Zulu.Worker"),
    "deploy/canary/deployables/zuluish.json": descriptor("zuluish", "src/Services/Zuluish"),
    "deploy/canary/test_reference_services.py": "# Removed with: Yankee, Zulu\n",
    "deploy/canary/canary.py": "#!/usr/bin/env python3\n",
    "deploy/helm/smoke/yankee.sh": "# Removed with: Yankee\n",
    "deploy/helm/smoke/zulu.sh": "# Removed with: Zulu\n",
    "deploy/helm/edge/values.yaml": EDGE,
    "deploy/helm/yankee/values.yaml": YANKEE,
    "deploy/helm/zulu/values.yaml": values("zulu-api"),
    "deploy/helm/zulu-worker/values.yaml": values("zulu-worker"),
    "deploy/helm/zuluish/values.yaml": values("zuluish"),
    "deploy/helm/common/templates/_helpers.tpl": "{{- /* Shared by every chart. */}}\n",
    "deploy/helm/common/templates/_yankee.tpl": "{{- /* Removed with: Yankee */}}\n",
    "deploy/helm/common/templates/_zulu.tpl": "{{- /* Removed with: Zulu */}}\n",
    chart_files.PARTS: PARTS,
    chart_files.UMBRELLA: "# The list.\ndependencies:\n" + dependency("zulu")
    + "  # After zulu, which migrates\n  # its schema.\n" + dependency("zulu-worker")
    + dependency("zuluish") + dependency("yankee") + "  # Last.\n" + dependency("edge"),
}


class ChartFilesTests(unittest.TestCase):
    def without(self, service: str, tree: dict[str, str] = TREE):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for relative, text in tree.items():
                (root / relative).parent.mkdir(parents=True, exist_ok=True)
                (root / relative).write_text(text, encoding="utf-8", newline="")
            return chart_files.without_charts(root, Names(service))

    def test_every_release_of_the_service_goes_and_no_other_service_s(self):
        _, deleted = self.without("Zulu")

        self.assertEqual(
            deleted,
            [
                "deploy/canary/deployables/zulu-api.json",
                "deploy/canary/deployables/zulu-worker.json",
                "deploy/helm/zulu",
                "deploy/helm/zulu-worker",
                "deploy/helm/smoke/zulu.sh",
                "deploy/canary/test_reference_services.py",
                "deploy/helm/common/templates/_zulu.tpl",
            ])

    def test_the_library_chart_s_lists_lose_the_service_s_charts_and_no_other_line(self):
        edits, _ = self.without("Zulu")

        self.assertEqual(edits[chart_files.PARTS], PARTS.replace("\nzulu\n", "\n").replace("zulu-worker\n", ""))

    def test_the_umbrella_loses_the_dependency_and_the_comment_that_opens_it(self):
        edits, _ = self.without("Zulu")

        self.assertEqual(
            edits[chart_files.UMBRELLA],
            "# The list.\ndependencies:\n" + dependency("zuluish") + dependency("yankee")
            + "  # Last.\n" + dependency("edge"))

    def test_a_peer_s_fence_loses_the_workload_and_an_emptied_list_is_stated_empty(self):
        edits, _ = self.without("Zulu")

        self.assertEqual(
            edits["deploy/helm/edge/values.yaml"],
            EDGE.replace("    - { workload: zulu-api, port: http }\n", ""))
        self.assertEqual(
            edits["deploy/helm/yankee/values.yaml"],
            YANKEE.replace(
                "  egressTo:\n    - { workload: zulu-api, port: grpc }   # the one hop\n",
                "  egressTo: []\n"))
        self.assertNotIn("deploy/helm/zuluish/values.yaml", edits)

    def test_line_endings_are_kept(self):
        edits, _ = self.without("Yankee", {path: text.replace("\n", "\r\n") for path, text in TREE.items()})

        for relative, text in edits.items():
            with self.subTest(file=relative):
                self.assertEqual(text.count("\n"), text.count("\r\n"))

    def test_a_chart_the_umbrella_never_listed_is_refused(self):
        tree = {**TREE, chart_files.UMBRELLA: "dependencies:\n" + dependency("edge")}

        with self.assertRaisesRegex(ScaffoldError, "no dependency on zulu, zulu-worker"):
            self.without("Zulu", tree)

    def test_a_chart_that_names_no_workload_is_refused(self):
        with self.assertRaisesRegex(ScaffoldError, "zulu/values.yaml: no `workload.name`"):
            self.without("Zulu", {**TREE, "deploy/helm/zulu/values.yaml": "replicaCount: 1\n"})

    def test_a_service_with_no_chart_changes_nothing(self):
        self.assertEqual(self.without("Xray"), ({}, []))
        self.assertEqual(self.without("Zulu", {"README.md": ""}), ({}, []))


if __name__ == "__main__":
    unittest.main()
