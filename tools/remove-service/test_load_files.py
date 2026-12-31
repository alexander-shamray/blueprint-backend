"""What a removed service takes out of the load runs, in a made-up tree (ADR-450).

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import load_files
from new_service import Names, ScaffoldError

SLO = "deploy/observability/slo"
README = load_files.README


def reading(service: str) -> str:
    return f"    {{\n        service: '{service}',\n        query: (range) =>\n            `x[${{range}}]`,\n    }},\n"


TREE = {
    f"{SLO}/slo.js": "// Removed with care.\nimport { rows } from './journey.js';\n",
    f"{SLO}/journey.js": f"// Removed with: Yankee, Zulu\nexport const R = [\n{reading('Xray')}{reading('Whisky')}];\n",
    f"{SLO}/no-journey.js": "// None.\nexport const R = [];\n",
    f"{SLO}/gate.test.js": "// Removed with: Zulu\n",
    f"{SLO}/products.sql": "-- Removed with: Zulu\nSELECT 1;\n",
    f"{SLO}/journey.md": "<!-- Removed with: Yankee, Zulu -->\n# Zulu\n",
    README: "# Runs\n\nThe run.\n\n[`slo/journey.md`](slo/journey.md) says\nmore.\n\nThe end.\n",
}


class LoadFilesTests(unittest.TestCase):
    def without(self, service: str, tree: dict[str, str] = TREE, updated: dict[str, str] | None = None):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for relative, text in tree.items():
                (root / relative).parent.mkdir(parents=True, exist_ok=True)
                (root / relative).write_text(text, encoding="utf-8", newline="")
            return load_files.without_load_runs(root, Names(service), updated or {})

    def test_the_journey_goes_with_a_service_it_needs_and_the_run_that_refuses_takes_its_place(self):
        edits, deleted = self.without("Zulu")

        self.assertEqual(
            edits,
            {
                f"{SLO}/journey.js": TREE[f"{SLO}/no-journey.js"],
                README: "# Runs\n\nThe run.\n\nThe end.\n",
            })
        self.assertEqual(
            deleted,
            [f"{SLO}/{name}" for name in ("gate.test.js", "no-journey.js", "journey.md", "products.sql")])

    def test_a_file_that_does_not_name_the_service_stays(self):
        _, deleted = self.without("Yankee")

        self.assertEqual(deleted, [f"{SLO}/no-journey.js", f"{SLO}/journey.md"])

    def test_a_service_the_journey_only_reads_takes_its_reading_alone(self):
        edits, deleted = self.without("Xray")

        self.assertEqual(edits, {f"{SLO}/journey.js": TREE[f"{SLO}/journey.js"].replace(reading("Xray"), "")})
        self.assertEqual(deleted, [])

    def test_line_endings_and_an_earlier_edit_of_the_readme_are_kept(self):
        tree = {relative: text.replace("\n", "\r\n") for relative, text in TREE.items()}
        earlier = {README: tree[README].replace("The run.", "The runs.")}

        edits, _ = self.without("Zulu", tree, earlier)

        self.assertEqual(edits[README], "# Runs\r\n\r\nThe runs.\r\n\r\nThe end.\r\n")
        self.assertEqual(edits[f"{SLO}/journey.js"], "// None.\r\nexport const R = [];\r\n")

    def test_a_journey_nothing_can_stand_in_for_is_refused(self):
        tree = {relative: text for relative, text in TREE.items() if not relative.endswith("no-journey.js")}

        with self.assertRaisesRegex(ScaffoldError, "no no-journey.js to take its place"):
            self.without("Zulu", tree)

    def test_a_service_no_run_names_and_a_tree_with_no_run_change_nothing(self):
        self.assertEqual(self.without("Victor"), ({}, []))
        self.assertEqual(self.without("Zulu", {"README.md": ""}), ({}, []))


if __name__ == "__main__":
    unittest.main()
