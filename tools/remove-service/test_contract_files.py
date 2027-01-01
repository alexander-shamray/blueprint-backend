"""A removed service's contracts and its part of the map of personal data, over made-up files and the repository's own.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import contract_files
from new_service import Names
from test_what_is_left import REPO_ROOT, emptied

CONTRACTS, SAMPLES = contract_files.CONTRACTS, contract_files.SAMPLES


class ContractFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for name in ("Yankee", "Zulu"):
            self.write(f"src/Services/{name}/{name}.cs", "")
            self.contract(name, "")
            self.write(f"{SAMPLES}/{name}/Samples.cs", f"using Common.Contracts.{name}.V1;\n")

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def contract(self, name: str, used: str) -> None:
        self.write(f"{CONTRACTS}/{name}/V1/Happened.cs", f"{used}namespace Common.Contracts.{name}.V1;\n")

    def gone(self, name: str, *deleted: str, updated: dict[str, str] | None = None) -> list[str]:
        return contract_files.without_contracts(
            self.root,
            Names(name),
            [f"src/Services/{name}", *deleted],
            updated or {})

    def test_contracts_nothing_left_names_go_with_their_samples(self):
        self.assertEqual(self.gone("Yankee"), [f"{CONTRACTS}/Yankee", f"{SAMPLES}/Yankee"])

    def test_a_consumer_keeps_them_and_a_comment_or_a_string_does_not(self):
        for text, kept in (
            ("using Common.Contracts.Yankee.V1;\n", True),
            ("using V2 = Common.Contracts.Yankee.V2;\n", True),
            ("// Common.Contracts.Yankee.V1 is heard elsewhere\n", False),
            ('const string Name = "Common.Contracts.Yankee.V1:Happened";\n', False),
        ):
            with self.subTest(text=text):
                self.write("src/BFF/Bus.cs", text)
                self.assertEqual(self.gone("Yankee") == [], kept)

    def test_a_consumer_this_removal_takes_or_edits_keeps_nothing(self):
        self.write("src/BFF/Bus.cs", "using Common.Contracts.Yankee.V1;\n")
        self.assertNotEqual(self.gone("Yankee", "src/BFF/Bus.cs"), [])
        self.assertNotEqual(self.gone("Yankee", updated={"src/BFF/Bus.cs": "// nothing heard\n"}), [])

    def test_the_last_consumer_takes_the_contracts_of_a_service_removed_before_it(self):
        self.write("src/Services/Zulu/Zulu.cs", "using Common.Contracts.Yankee.V1;\n")
        self.assertEqual(self.gone("Yankee"), [])
        (self.root / "src/Services/Yankee/Yankee.cs").unlink()
        (self.root / "src/Services/Yankee").rmdir()
        self.assertEqual(
            self.gone("Zulu"),
            [f"{CONTRACTS}/Yankee", f"{SAMPLES}/Yankee", f"{CONTRACTS}/Zulu", f"{SAMPLES}/Zulu"])

    def test_a_contract_made_of_another_keeps_it_only_while_it_stays_itself(self):
        self.contract("Zulu", "using Common.Contracts.Yankee.V1;\n")
        self.assertEqual(self.gone("Yankee"), [])
        (self.root / "src/Services/Yankee/Yankee.cs").unlink()
        (self.root / "src/Services/Yankee").rmdir()
        self.assertEqual(len(self.gone("Zulu")), 4)
        self.write("src/BFF/Bus.cs", "using Common.Contracts.Zulu.V1;\n")
        self.assertEqual(self.gone("Zulu"), [])

    def test_the_map_loses_the_rows_and_the_blocks_of_the_service(self):
        text = (
            "| Holding | Owner |\n|---|---|\n"
            "| `y.Rows` | Yankee | a |\n"
            "| `b.Rows` | The BFF | of Yankee's orders <!-- Removed with: Yankee --> |\n"
            "| A carrier | shown | `deploy/helm/yankee/values.yaml` |\n"
            "| `z.Rows` | Zulu | kept for Yankee |\n\n"
            "<!-- Removed with: Yankee -->\nYankee keeps none.\n<!-- /Removed with -->\n\n"
            "<!-- Removed with the last of: Yankee, Zulu -->\nNor do both.\n<!-- /Removed with -->\n")
        left = contract_files.without_rows(text, Names("Yankee"), {"Zulu"})
        self.assertEqual(
            left,
            "| Holding | Owner |\n|---|---|\n| `z.Rows` | Zulu | kept for Yankee |\n\n"
            "<!-- Removed with the last of: Yankee, Zulu -->\nNor do both.\n<!-- /Removed with -->\n")
        self.assertEqual(
            contract_files.without_rows(left, Names("Zulu"), set()),
            "| Holding | Owner |\n|---|---|\n")

    def test_every_owner_in_the_repositorys_map_is_one_the_tool_knows(self):
        # A row under an owner spelled another way would outlive its service.
        text = (REPO_ROOT / contract_files.MAP).read_text(encoding="utf-8")
        services = {path.name for path in (REPO_ROOT / "src/Services").iterdir() if path.is_dir()}
        owners = {
            line.strip("| ").split(" | ")[1]
            for line in text.split("\n") if line.startswith("| ") and len(line.split(" | ")) == 6}
        others = {"Owner", "The BFF", "The deployment", "The realm's operator"}
        self.assertEqual(
            {o for o in owners - services - others if not o.startswith(("Each ", "Every "))},
            set())

    def test_the_empty_platform_holds_no_contract_no_sample_and_no_row_of_a_service(self):
        # on-purpose.txt admits src/BuildingBlocks/ and docs/, so nothing else would refuse a contract or a row.
        root, services = emptied().root, emptied().services
        for directory in (CONTRACTS, SAMPLES):
            self.assertEqual([path.name for path in (root / directory).iterdir() if path.is_dir()], [])
        text = (root / contract_files.MAP).read_text(encoding="utf-8")
        self.assertNotIn("Removed with", text)
        owners = {line.split(" | ")[1] for line in text.splitlines() if line.startswith("| ")}
        self.assertEqual(owners & {service.pascal for service in services}, set())
        self.assertEqual([s.lower for s in services if f"`deploy/helm/{s.lower}/" in text], [])


if __name__ == "__main__":
    unittest.main()
