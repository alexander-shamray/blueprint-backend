"""What a part of the BFF leaves in its store, its account and the tools, over made-up files and the repository's own.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import projection_files
from new_service import Names, ScaffoldError
from test_what_is_left import REPO_ROOT, emptied

MIGRATIONS = projection_files.MIGRATIONS
ROW = f"{projection_files.STORE}/YankeeRow.cs"
PART = f"{projection_files.MESSAGING}/DependencyInjection.Yankee.cs"
ENTITY = """\
            modelBuilder.Entity("{0}", b =>
                {{
                    b.ToTable("T", "bff", t =>
                        {{
                            t.HasCheckConstraint("C", "1 = 1");
                        }});
                }});
"""
YANKEE, ZULU = "Web.Bff.Persistence.YankeeRow", "Web.Bff.Persistence.ZuluRow"
MODEL = "class M\n{{\n        void Build()\n        {{\n{}#pragma warning restore 612, 618\n        }}\n}}\n"
GRANT = {
    "configure": r"^(bff-|Common\.Contracts\.(Yankee|Zulu)\.V1:|Common\.Contracts\.Yankee\.V2:|MassTransit:)",
    "write": r"^(bff-|yankee-answers$|MassTransit:)",
    "read": r"^(bff-|MassTransit:(ReceiveFault$|Fault--(Common\.Contracts\.(Yankee\.V2:(A|B)|Zulu\.V1:C)--$|Web\.Bff:)))",
}


class ProjectionFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.write(ROW, "// Removed with: Yankee\npublic sealed class YankeeRow;\n")

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))

    def test_a_model_loses_each_statement_of_a_row_that_went_and_keeps_the_rest_as_it_was(self):
        snapshot = f"{MIGRATIONS}/BffDbContextModelSnapshot.cs"
        yankee, zulu = ENTITY.format(YANKEE), ENTITY.format(ZULU)
        for entities in ([yankee, zulu, yankee], [zulu, yankee], [yankee, zulu]):
            self.write(snapshot, MODEL.format("\n".join(entities)))
            edits = projection_files.without_entities(self.root, [ROW])
            self.assertEqual(edits, {snapshot: MODEL.format(zulu).replace("\n", "\r\n")})
        self.assertEqual(projection_files.without_entities(self.root, []), {})

    def test_a_model_that_names_the_row_elsewhere_is_refused(self):
        other = ENTITY.format(ZULU).replace("b.ToTable", f'b.HasOne("{YANKEE}", null);\n                    b.ToTable')
        self.write(f"{MIGRATIONS}/1_Add.Designer.cs", MODEL.format(other))

        with self.assertRaisesRegex(ScaffoldError, "1_Add.Designer.cs: still names Web.Bff.Persistence.YankeeRow"):
            projection_files.without_entities(self.root, [ROW])

    def test_a_migration_takes_the_model_beside_it(self):
        self.write(f"{MIGRATIONS}/1_Add.cs", "class Add;\n")
        self.write(f"{MIGRATIONS}/1_Add.Designer.cs", "class Add;\n")

        # A half split into a file of its own has no model.
        self.assertEqual(
            projection_files.designers_of(self.root, [f"{MIGRATIONS}/1_Add.cs", f"{MIGRATIONS}/0_Made.Yankee.cs", ROW]),
            [f"{MIGRATIONS}/1_Add.Designer.cs"])

    def heard(self, stays: str, sends: str = "") -> dict[str, str] | None:
        accounts = [{"user": user, **GRANT} for user in ("bff-svc", "zulu-svc")]
        self.write(projection_files.DEFINITIONS, json.dumps({"permissions": accounts}, indent=2) + "\n")
        self.write(PART, "using Common.Contracts.Yankee.V1;\nusing Common.Contracts.Yankee.V2;\n" + sends)
        self.write(f"{projection_files.MESSAGING}/DependencyInjection.cs", stays)
        edits = projection_files.without_heard(self.root, [PART], {})
        if not edits:
            return None
        bff, other = json.loads(edits[projection_files.DEFINITIONS])["permissions"]
        self.assertEqual(other, accounts[1])
        return {verb: bff[verb] for verb in GRANT}

    def test_the_account_loses_what_only_the_part_heard(self):
        self.assertEqual(
            self.heard("using Common.Contracts.Zulu.V1; // not Common.Contracts.Yankee.V1\n"),
            {
                "configure": r"^(bff-|Common\.Contracts\.Zulu\.V1:|MassTransit:)",
                "write": GRANT["write"],
                "read": r"^(bff-|MassTransit:ReceiveFault$|MassTransit:Fault--Common\.Contracts\.Zulu\.V1:C--$|"
                        r"MassTransit:Fault--Web\.Bff:)",
            })
        self.assertIsNone(self.heard("using Common.Contracts.Yankee.V1;\nusing Common.Contracts.Yankee.V2;\n"))

    def test_the_account_loses_the_exchange_that_only_the_part_sent_to(self):
        address = 'Uri Answers = new("exchange:yankee-answers");\n'
        contracts = "using Common.Contracts.Yankee.V1;\nusing Common.Contracts.Yankee.V2;\n"

        self.assertEqual(
            self.heard(contracts, address),
            {**GRANT, "write": r"^(bff-|MassTransit:)"})
        self.assertIsNone(self.heard(contracts + address, address))

    def test_a_tool_goes_whole_with_its_line_of_the_solution(self):
        for name in ("Yankee", "Zulu"):
            self.write(f"src/Services/{name}/a.txt", "")
            self.write(f"tools/{name.lower()}-replay/EntryPoint.cs", f"// Removed with: {name}\nclass E;\n")
        project = '    <Project Path="tools/{0}-replay/R.csproj" />\n'
        self.write(projection_files.SLNX, project.format("yankee") + project.format("zulu"))

        tools = projection_files.tools_of(self.root, Names("Yankee"))

        self.assertEqual(tools, ["tools/yankee-replay"])
        self.assertEqual(
            projection_files.without_tools(self.root, tools, {}),
            {projection_files.SLNX: project.format("zulu").replace("\n", "\r\n")})
        self.assertEqual(projection_files.without_tools(self.root, [], {}), {})


class RealProjectionTests(unittest.TestCase):
    def test_the_empty_platform_has_no_order_in_its_store_and_no_tool_to_replay_one(self):
        root = emptied().root

        for path in (root / projection_files.STORE).rglob("*.cs"):
            if "obj" not in path.parts:
                self.assertNotRegex(path.read_text(encoding="utf-8"), r"\bOrder\w*Row\b|\bbff\.Orders\b", path.name)
        self.assertFalse((root / "tools/bff-replay").exists())
        self.assertNotIn("bff-replay", (root / projection_files.SLNX).read_text(encoding="utf-8"))

    def test_the_empty_platform_s_bff_hears_nothing_and_owns_its_names_alone(self):
        definitions = json.loads((emptied().root / projection_files.DEFINITIONS).read_text(encoding="utf-8"))
        grant = next(entry for entry in definitions["permissions"] if entry["user"] == projection_files.ACCOUNT)

        self.assertEqual((grant["configure"], grant["write"]), ("^(bff-|MassTransit:)",) * 2)
        self.assertNotIn("Common", grant["read"])

    def test_every_migration_that_stays_keeps_its_model_and_none_is_left_without_one(self):
        directory = emptied().root / MIGRATIONS
        models = {path.name.removesuffix(".Designer.cs") for path in directory.glob("*.Designer.cs")}

        self.assertTrue(models)
        self.assertEqual(models, {path.stem for path in directory.glob("2*.cs") if path.name.count(".") == 1})
        self.assertLessEqual(models, {path.stem for path in (REPO_ROOT / MIGRATIONS).glob("2*.cs")})


if __name__ == "__main__":
    unittest.main()
