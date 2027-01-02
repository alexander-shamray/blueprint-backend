"""The third parties' half of a removal, over made-up trees. Run: cd tools/remove-service && py -3.14 -m unittest"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import simulator_files
from new_service import Names

ROW = "| {0} | [`{0}-v1.yaml`]({0}-v1.yaml) | [`{0}.md`]({0}.md) | [`x`](../../deploy/compose/{0}-simulator/README.md) |"
TREE = {
    "deploy/compose/zulu-simulator/README.md": "<!-- Removed with: Zulu -->\n# Z\n",
    "deploy/compose/zulu-simulator/mappings/a.json": "{}",
    "deploy/compose/shared-simulator/README.md": "# Shared\n",
    "deploy/compose/docker-compose.zulu.yml": "# Removed with: Yankee, Zulu\n  c:\n    image: over:1\n",
    "deploy/compose/docker-compose.yml": "services:\n  # Removed with: Zulu\n    image: both:1\n",
    "deploy/compose/services/zulu.yml": "  a:\n    image: unit:1\n  b:\n    image: both:1\n",
    "deploy/compose/infrastructure.yml":
        "  # Removed with: Zulu\n    image: block:1\n  # /Removed with\n    image: x:1\n",
    "deploy/compose/images/Dockerfile":
        "# M\nFROM both:1 AS both\nFROM block:1 AS block\nFROM unit:1 AS unit\nFROM over:1 AS over\nFROM x:1\n",
    "docs/protocols/zulu-v1.yaml": "# Removed with: Zulu\nopenapi: 3.1.0\n",
    "docs/protocols/zulu.md": "<!-- Removed with: Zulu -->\n# Z\n",
    "docs/protocols/shared-v1.yaml": "openapi: 3.1.0\n",
    "docs/protocols/shared.md": "<!-- Removed with: Zulu -->\n# S\n",
    "docs/protocols/README.md": "\n".join(["# P", "", ROW.format("zulu"), ROW.format("shared"), "", "End.", ""]),
    "tools/zulu-simulator/Zulu.csproj": "<!-- Removed with: Zulu -->\r\n<Project />\r\n",
    ".github/workflows/zulu-simulator.yml": "# Removed with: Zulu\nname: Zulu simulator\n",
    ".github/workflows/compose.yml": "  up\n  # Removed with: Walker\n  walk\n  # /Removed with\n  down\n",
    ".github/release-gate/two.py": "#!/usr/bin/env python3\n# Removed with: Walker\nrun()\n",
    "deploy/compose/walk.sh": "#!/usr/bin/env bash\n# Removed with: Walker\nwalk\n",
    "deploy/compose/stay.sh": "#!/usr/bin/env bash\necho 1\n# Removed with: Walker\n",
    "tools/game-day/README.md": "<!-- Removed with: Walker -->\n# G\n",
    "tools/game-day/scenarios/a.py": "",
    ".github/workflows/main-red.yml": "    workflows:\n      - CI\n      - Zulu simulator\n      - Zulu simulator 2\n",
    "Platform.slnx": '    <Project Path="tools/zulu-simulator/Zulu.csproj" />\n    <Project Path="tools/other/O.csproj" />\n',
}


class SimulatorFilesTests(unittest.TestCase):
    def removed(self, name: str, updated: dict[str, str] | None = None) -> tuple[dict[str, str], list[str]]:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for path, text in TREE.items():
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                (root / path).write_bytes(text.encode("utf-8"))
            edits, gone = simulator_files.without_simulators(
                root,
                Names(name),
                updated or {},
                ["deploy/compose/services/zulu.yml"] if name == "Zulu" else [])
            self.lost = simulator_files.lost_stages(root, edits)
            return edits, gone

    def test_what_says_so_on_its_first_line_goes_and_a_readme_or_a_project_speaks_for_its_directory(self):
        _, gone = self.removed("Zulu")

        expected = [
            "deploy/compose/zulu-simulator",
            "tools/zulu-simulator",
            "deploy/compose/docker-compose.zulu.yml",
            ".github/workflows/zulu-simulator.yml",
            "docs/protocols/zulu-v1.yaml",
            "docs/protocols/shared.md",
            "docs/protocols/zulu.md",
        ]
        self.assertEqual(gone, expected)

    def test_a_removed_document_takes_its_row_and_a_removed_page_leaves_a_dash(self):
        edits, _ = self.removed("Zulu")

        row = ROW.format("shared").replace("[`shared.md`](shared.md)", "—")
        self.assertEqual(edits["docs/protocols/README.md"], f"# P\n\n{row}\n\nEnd.\n")

    def test_the_solution_loses_the_project_over_the_edits_already_made_and_main_red_the_workflow(self):
        edits, _ = self.removed("Zulu", {"Platform.slnx": TREE["Platform.slnx"] + "<!-- kept -->\n"})

        self.assertEqual(edits["Platform.slnx"], '    <Project Path="tools/other/O.csproj" />\n<!-- kept -->\n')
        self.assertEqual(
            edits[".github/workflows/main-red.yml"],
            "    workflows:\n      - CI\n      - Zulu simulator 2\n")

    def test_the_mirror_loses_the_images_only_a_removed_compose_file_or_block_pinned(self):
        edits, _ = self.removed("Zulu")

        self.assertEqual(self.lost, {"unit", "over", "block"})
        self.assertEqual(edits["deploy/compose/images/Dockerfile"], "# M\nFROM both:1 AS both\nFROM x:1\n")

    def test_a_run_goes_by_the_line_under_its_shebang_and_leaves_its_step_out_of_the_workflow(self):
        edits, gone = self.removed("Walker")

        self.assertEqual(gone, ["tools/game-day", ".github/release-gate/two.py", "deploy/compose/walk.sh"])
        self.assertEqual(edits[".github/workflows/compose.yml"], "  up\n  down\n")

    def test_the_releases_lose_the_blocks_that_are_the_services_and_stay_json(self):
        block = '  "{0}": {{\n    "a": {{ "b": 1 }}\n  }}{1}\n'
        text = "{\n" + block.format("zulu-api", ",") + block.format("zulus", ",") + block.format("zulu", "") + "}\n"

        left = simulator_files.without_releases(text, Names("Zulu"))

        self.assertEqual(json.loads(left), {"zulus": {"a": {"b": 1}}})
        self.assertEqual(simulator_files.without_releases(text, Names("Yankee")), text)

    def test_a_service_nothing_here_belongs_to_changes_nothing(self):
        self.assertEqual(self.removed("Xray"), ({}, []))


if __name__ == "__main__":
    unittest.main()
