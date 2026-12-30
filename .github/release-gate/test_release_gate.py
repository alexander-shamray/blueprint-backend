"""The release gate's refusals, each beside the change it must let through, and its coverage of this repository."""

from __future__ import annotations

import contextlib
import io
import json
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

import release_gate as gate

SERVICE = "src/Services/Sample"
MIGRATIONS = f"{SERVICE}/Sample.Infrastructure/Persistence/Migrations"
SNAPSHOT = f"{MIGRATIONS}/SampleDbContextModelSnapshot.cs"
STATUS = f"{SERVICE}/Sample.Domain/Status.cs"
ENTITY = f"{SERVICE}/Sample.Domain/Item.cs"
MAPPING = f"{SERVICE}/Sample.Infrastructure/Persistence/ItemConfiguration.cs"
SHAPES = "tests/Contracts/Sample/contract-shapes.json"
REASONS = "src/BuildingBlocks/Common.Contracts/Sample/V1/Reasons.cs"

ID = 'b.Property<Guid>("Id").HasColumnType("uniqueidentifier");'
KEY = 'b.HasKey("Id");'


def snapshot(*said: str, table: str = 'b.ToTable("Items", "sample");') -> str:
    body = "\n".join((ID, *said, KEY, table))
    return ("partial class SampleDbContextModelSnapshot : ModelSnapshot\n{\n"
            "    protected override void BuildModel(ModelBuilder modelBuilder)\n    {\n"
            "#pragma warning disable 612, 618\n"
            f'        modelBuilder.HasDefaultSchema("sample");\n'
            f'        modelBuilder.Entity("Sample.Domain.Item", b =>\n            {{\n{body}\n            }});\n'
            "#pragma warning restore 612, 618\n    }\n}\n")


def migration(up: str, down: str = "") -> str:
    return ("partial class M : Migration\n{\n    protected override void Up(MigrationBuilder migrationBuilder)\n    {\n"
            f"{up}\n    }}\n    protected override void Down(MigrationBuilder migrationBuilder)\n    {{\n"
            f"{down}\n    }}\n}}\n")


def add(name: str, rest: str) -> str:
    return f'migrationBuilder.AddColumn<int>(name: "{name}", schema: "sample", table: "Items", {rest});'


def stored(members: str, uses: str) -> dict[str, str]:
    return {
        STATUS: f"namespace Sample.Domain;\npublic enum Status {{ {members} }}\n",
        ENTITY: "namespace Sample.Domain;\npublic sealed class Item\n{\n"
                f"    public Status Status {{ get; private set; }}\n{uses}\n}}\n",
        MAPPING: "builder.Property(i => i.Status)\n    .HasConversion<string>()\n    .HasMaxLength(16);\n"}


class Tree(gate.Revision):
    """A revision held in memory."""

    def __init__(self, files: dict[str, str]) -> None:
        self.blobs = files

    def read(self, paths: list[str]) -> dict[str, str]:
        return {path: self.blobs[path] for path in paths}


class Compared(unittest.TestCase):
    """The running version's files, and what the change does to them; None removes one."""

    def compared(self, old: dict[str, str], new: dict[str, str | None]) -> tuple[list[gate.Break], list[str]]:
        after = {path: text for path, text in {**old, **new}.items() if text is not None}
        return gate.compare(Tree(old), Tree(after))

    def names(self, old: dict[str, str], new: dict[str, str | None]) -> list[str]:
        return [each.what for each in self.compared(old, new)[0]]

    def columns(self, old: str, new: str, up: str = "") -> list[str]:
        files: dict[str, str | None] = {SNAPSHOT: snapshot(new)}
        if up:
            files[f"{MIGRATIONS}/20260102000000_Second.cs"] = migration(up)
        return self.names({SNAPSHOT: snapshot(old)}, files)


class SchemaTests(Compared):
    COUNT = 'b.Property<int>("Count").HasColumnType("int");'
    NAME = 'b.Property<string>("Name").IsRequired().HasColumnType("nvarchar(20)");'

    def test_a_removed_column_and_a_removed_table_are_refused(self) -> None:
        self.assertEqual(["sample.Items.Count removed"], self.columns(self.COUNT, ""))
        self.assertEqual(
            ["sample.Items removed"],
            self.names({SNAPSHOT: snapshot()}, {SNAPSHOT: snapshot(table='b.ToTable("Things", "sample");')}))

    def test_a_column_the_running_version_stopped_mapping_may_be_dropped(self) -> None:
        self.assertEqual([], self.columns("", "", 'migrationBuilder.DropColumn(name: "Old", table: "Items");'))

    def test_a_renamed_column_is_a_removed_one(self) -> None:
        renamed = self.COUNT.replace(".HasColumnType", '.HasColumnName("Total").HasColumnType')
        self.assertIn("sample.Items.Count removed", self.columns(self.COUNT, renamed))

    def test_a_required_column_needs_a_default(self) -> None:
        self.assertEqual(
            ["sample.Items.Count required with no default"],
            self.columns("", self.COUNT, add("Count", "nullable: false")))
        self.assertEqual([], self.columns("", self.COUNT, add("Count", "nullable: false, defaultValue: 0")))
        self.assertEqual([], self.columns("", self.COUNT.replace(";", ".HasDefaultValue(0);")))
        self.assertEqual([], self.columns("", self.COUNT.replace("<int>", "<int?>")))

    def test_a_default_a_later_migration_takes_away_is_no_default(self) -> None:
        first = add("Count", "nullable: false, defaultValue: 0")
        alter = 'migrationBuilder.AlterColumn<int>(name: "Count", table: "Items", nullable: false, oldDefaultValue: 0);'
        self.assertEqual(
            ["sample.Items.Count required with no default"],
            self.columns("", self.COUNT, f"{first}\n{alter}"))

    def test_a_default_in_down_counts_for_nothing(self) -> None:
        down = migration(add("Count", "nullable: false"), add("Count", "nullable: false, defaultValue: 0"))
        self.assertEqual(
            ["sample.Items.Count required with no default"],
            self.names(
                {SNAPSHOT: snapshot()},
                {SNAPSHOT: snapshot(self.COUNT), f"{MIGRATIONS}/20260102000000_Second.cs": down}))

    def test_a_type_may_grow_and_not_change(self) -> None:
        self.assertEqual([], self.columns(self.NAME, self.NAME.replace("20", "40")))
        self.assertEqual([], self.columns(self.NAME, self.NAME.replace("20", "max")))
        self.assertEqual(1, len(self.columns(self.NAME, self.NAME.replace("20", "10"))))
        self.assertEqual(1, len(self.columns(self.NAME, self.NAME.replace("nvarchar", "varchar"))))
        self.assertEqual(1, len(self.columns(self.NAME, self.NAME.replace("nvarchar", "nchar"))))
        self.assertEqual([], self.columns(self.NAME.replace("nvarchar", "varchar"), self.NAME))
        self.assertEqual(
            ["sample.Items.Count int -> decimal(19,3)"],
            self.columns(self.COUNT, 'b.Property<decimal>("Count").HasColumnType("decimal(19,3)");'))
        money = 'b.Property<decimal>("Sum").HasColumnType("decimal(9,2)");'
        self.assertEqual([], self.columns(money, money.replace("9,2", "19,2")))
        self.assertEqual(1, len(self.columns(money, money.replace("9,2", "19,4"))))

    def test_null_is_refused_in_both_directions(self) -> None:
        loose = self.COUNT.replace("<int>", "<int?>")
        self.assertEqual(["sample.Items.Count may be null"], self.columns(self.COUNT, loose))
        self.assertEqual(["sample.Items.Count may not be null"], self.columns(loose, self.COUNT))

    def test_a_removed_default_is_refused(self) -> None:
        self.assertEqual(
            ["sample.Items.Count default removed"],
            self.columns(self.COUNT.replace(";", ".HasDefaultValue(1);"), self.COUNT))

    def test_a_new_unique_index_is_refused_unless_older_rows_cannot_meet_it(self) -> None:
        unique = 'b.HasIndex("Count").IsUnique();'
        self.assertEqual(["sample.Items unique on Count"], self.columns(self.COUNT, self.COUNT + unique))
        self.assertEqual([], self.columns(self.COUNT, self.COUNT + unique.replace(".IsUnique()", "")))
        both = 'b.HasIndex("Count", "Name").IsUnique();'
        self.assertEqual([], self.columns(self.COUNT + self.NAME + unique, self.COUNT + self.NAME + both))
        new = ('b.Property<int?>("Code").HasColumnType("int");'
               'b.HasIndex("Code").IsUnique().HasFilter("[Code] IS NOT NULL");')
        self.assertEqual([], self.columns(self.COUNT, self.COUNT + new))

    def test_a_unique_index_over_a_defaulted_column_is_refused(self) -> None:
        code = 'b.Property<int>("Code").HasColumnType("int").HasDefaultValue(0);'
        self.assertEqual(
            ["sample.Items unique on Count, Code"],
            self.columns(self.COUNT, self.COUNT + code + 'b.HasIndex("Count", "Code").IsUnique();'))
        self.assertEqual(
            ["sample.Items unique on Count"],
            self.columns(
                self.COUNT,
                self.COUNT + code.replace("<int>", "<int?>").replace(".HasDefaultValue(0)", "")
                + 'b.HasIndex("Count").IsUnique().HasFilter("[Code] IS NULL");'))

    def test_a_narrower_key_is_refused_and_a_wider_one_is_not(self) -> None:
        def keyed(key: str) -> dict[str, str]:
            return {SNAPSHOT: snapshot(self.COUNT).replace('b.HasKey("Id")', f"b.HasKey({key})")}

        self.assertEqual(["sample.Items unique on Id"], self.names(keyed('"Id", "Count"'), keyed('"Id"')))
        self.assertEqual([], self.names(keyed('"Id"'), keyed('"Id", "Count"')))

    def test_a_foreign_key_on_a_new_column_passes_only_while_it_is_empty(self) -> None:
        def linked(rest: str) -> str:
            return (f'b.Property<int?>("Code").HasColumnType("int"){rest};'
                    'b.HasOne("Other", null).WithMany().HasForeignKey("Code");')

        self.assertEqual([], self.columns("", linked("")))
        self.assertEqual(["sample.Items foreign key on Code"], self.columns("", linked(".HasDefaultValue(1)")))
        moved = linked("").replace("Other", "Another")
        self.assertEqual(["sample.Items foreign key on Code"], self.columns(linked(""), moved))

    def test_a_check_constraint_that_only_loosens_passes(self) -> None:
        def ruled(rule: str, name: str = "CK_Items") -> dict[str, str]:
            table = f'b.ToTable("Items", "sample", t => {{ t.HasCheckConstraint("{name}", "{rule}"); }});'
            return {SNAPSHOT: snapshot(self.COUNT, table=table)}

        few, two, three = "[Count] IN (1)", "[Count] IN (1, 2)", "[Count] NOT IN (1, 2)"
        self.assertEqual([], self.names(ruled(few), ruled(two)))
        self.assertEqual([], self.names(ruled(few), ruled(few, "CK_Other")))
        self.assertEqual(["sample.Items check CK_Items"], self.names(ruled(two), ruled(few)))
        self.assertEqual(["sample.Items check CK_Items"], self.names(ruled("[Count] NOT IN (1)"), ruled(three)))
        self.assertEqual(["sample.Items check CK_Items"], self.names(ruled(f"NOT ({few})"), ruled(f"NOT ({two})")))

    def test_a_check_constraint_over_older_columns_is_refused(self) -> None:
        def checked(rule: str) -> str:
            table = f'b.ToTable("Items", "sample", t => {{ t.HasCheckConstraint("CK_Items", "{rule}"); }});'
            return snapshot(self.COUNT, 'b.Property<int?>("Code").HasColumnType("int");', table=table)

        old = {SNAPSHOT: snapshot(self.COUNT)}
        self.assertEqual(["sample.Items check CK_Items"], self.names(old, {SNAPSHOT: checked("[Count] > 0")}))
        self.assertEqual(
            ([], ["sample.Items check CK_Items: over a new column"]),
            self.compared(old, {SNAPSHOT: checked("[Code] > 0")}))

    def test_nested_columns_are_read_where_they_are_stored(self) -> None:
        price = ('b.ComplexProperty(typeof(Dictionary<string, object>), "Price", "Item.Price#Money", b1 => {{ {0}'
                 'b1.Property<decimal>("Amount").HasColumnType("decimal(9,2)"); }});')
        owned = ('b.OwnsMany("Sample.Domain.Line", "Lines", b1 => { b1.Property<int>("Line").HasColumnType("int"); '
                 'b1.ToTable("Lines", "sample"); });')
        self.assertEqual([], self.columns("", price.format("")))
        self.assertEqual(
            ["sample.Items.Price_Amount required with no default"],
            self.columns("", price.format("b1.IsRequired(); ")))
        self.assertEqual(
            ["sample.Lines.Line removed"],
            self.columns(owned, owned.replace('Property<int>("Line")', 'Property<int?>("Number")')))

    def test_sql_written_by_hand_is_named_and_not_judged(self) -> None:
        path = f"{MIGRATIONS}/20260102000000_Second.cs"
        by_hand = migration('migrationBuilder.Sql("DROP TABLE x");')
        found, unread = self.compared({SNAPSHOT: snapshot()}, {path: by_hand})
        self.assertEqual(([], [f"{path}: SQL written by hand"]), (found, unread))

    def test_a_removed_service_is_no_break_and_a_removed_snapshot_is(self) -> None:
        self.assertEqual([], self.names({SNAPSHOT: snapshot()}, {SNAPSHOT: None}))
        self.assertEqual(
            [f"{SNAPSHOT} removed"],
            self.names({SNAPSHOT: snapshot(), ENTITY: "class Item;"}, {SNAPSHOT: None}))


class ValueTests(Compared):
    def test_2332s_change_is_refused_with_the_order_that_avoids_it(self) -> None:
        old = stored("Authorised, Declined", "    public void Decline() => Status = Status.Declined;")
        new = stored(
            "Pending, Authorised, Declined, Cancelled",
            "    public static Item Open(Guid id) => new(id, Status.Pending, 1);\n"
            "    public void Cancel()\n    {\n        if (Status != Status.Pending)\n            return;\n\n"
            "        Status = Status.Cancelled;\n    }")
        found, _ = self.compared(old, new)
        self.assertEqual(
            ["Status.Cancelled declared and written", "Status.Pending declared and written"],
            [each.what for each in found])
        self.assertEqual({("Sample", gate.VALUE)}, {(each.owner, each.order) for each in found})

    def test_the_two_versions_that_order_asks_for_both_pass(self) -> None:
        declared = stored(
            "Open, Closed, Held",
            "    public bool Is => Status == Status.Held || Status is Status.Open or Status.Held;\n"
            "    public int Rank => (Status, Is) switch { (Status.Held, true) => 1, _ => 0 };\n"
            "    public bool At(Item i) => i is { Status: Status.Held };")
        self.assertEqual([], self.names(stored("Open, Closed", ""), declared))
        writing = stored("Open, Closed, Held", "    void Hold() => Status = Status.Held;")
        self.assertEqual([], self.names(declared, writing))

    def test_an_enum_no_column_stores_by_name_is_not_read(self) -> None:
        old, new = stored("Open", ""), stored("Open, Held", "    void Hold() => Status = Status.Held;")
        self.assertEqual([], self.names({**old, MAPPING: ""}, {**new, MAPPING: ""}))

    def written(self, use: str) -> bool:
        old = stored("Open", "")
        return bool(self.names(old, stored("Open, Held", f"    {use}")))

    def test_a_write_is_found_in_each_shape_it_takes(self) -> None:
        for use in (
            "void A() => Status = Status.Held;",
            "Status A() { return Status.Held; }",
            "Status A(bool b) => b ? Status.Held : Status.Open;",
            "Status A(bool b) => b ? Status.Open : Status.Held;",
            "void A() => Owed.Add((Status.Held, 1));",
            "(Status, int) A() { return (Status.Held, 1); }",
            "Item A() => Make(1, status: Status.Held);",
            "string A() => nameof(Status.Held);",
            "string Sql = $\"UPDATE Items SET Status = '{nameof(Status.Held)}' WHERE Id = 1\";",
            "string Sql = $\"UPDATE Items SET Status = CASE Id WHEN 1 THEN '{nameof(Status.Held)}' END\";",
            "string Sql = $\"UPDATE Items SET Status = CASE WHEN EXISTS (SELECT 1 FROM x WHERE (y = 1)) "
            "THEN '{nameof(Status.Held)}' END\";"
        ):
            with self.subTest(use):
                self.assertTrue(self.written(use))

    def test_a_question_is_no_write_in_any_shape(self) -> None:
        for use in (
            "bool A(string s) => s == nameof(Status.Held);",
            "bool A() => (Status.Held) == Status;",
            "bool A(Item i) => i is { Id: 1, Status: Status.Held };",
            "int A() => Status switch { Status.Held => 1, _ => 0 };",
            "int A(int n) => (Status, n) switch { (Status.Held, 1) => 1, _ => 0 };",
            "string Sql = $\"UPDATE Items SET Id = 2 WHERE Status = '{nameof(Status.Held)}'\";",
            "string Sql = $\"UPDATE Items SET Id = CASE Status WHEN '{nameof(Status.Held)}' THEN 1 END\";",
            "string Sql = $\"SELECT Id WHERE 1 = CASE Id WHEN 1 THEN '{nameof(Status.Held)}' END\";",
            "string Filter = $\"[State] = N'{nameof(Status.Held)}'\";"
        ):
            with self.subTest(use):
                self.assertFalse(self.written(use))

    def test_a_value_is_removed_once_the_running_version_writes_it_no_more(self) -> None:
        writing = stored("Open, Held", "    void Hold() => Status = Status.Held;")
        self.assertEqual(["Status.Held removed"], self.names(writing, stored("Open", "")))
        self.assertEqual([], self.names(stored("Open, Held", ""), stored("Open", "")))

    def test_a_closed_set_removed_whole_is_refused_and_a_renamed_one_is_not(self) -> None:
        writing = stored("Held", "    void Hold() => Status = Status.Held;")
        self.assertEqual(["Status.Held removed"], self.names(writing, {STATUS: None, ENTITY: "class Item;"}))
        self.assertEqual(
            [],
            self.names(writing, {STATUS: "enum State { Held, Gone }", ENTITY: "class Item { State Status { get; } }"}))
        self.assertEqual([], self.names(writing, {STATUS: None, ENTITY: None, MAPPING: None}))

    def test_a_change_that_only_deletes_files_is_read(self) -> None:
        writer = f"{SERVICE}/Sample.Domain/Writer.cs"
        old = {
            REASONS: 'public static class Reasons { public const string Lost = "lost"; }',
            writer: "class W { string A() => Reasons.Lost; }",
            ENTITY: "class Item;"}
        self.assertEqual(["Reasons.Lost removed"], self.names(old, {REASONS: None, writer: None}))

    def test_a_contracts_closed_set_is_read_too(self) -> None:
        def reasons(*names: str) -> str:
            return "public static class Reasons\n{\n" + "".join(
                f'    public const string {name} = "{name}";\n' for name in names) + "}\n"

        self.assertEqual([], self.names({REASONS: reasons("Lost")}, {REASONS: reasons("Lost", "Late")}))
        self.assertEqual(
            ['Reasons.Lost "Lost" -> "gone"'],
            self.names({REASONS: reasons("Lost")}, {REASONS: reasons("Lost").replace('"Lost"', '"gone"')}))
        self.assertEqual(
            ["Reasons.Early declared and written"],
            self.names(
                {REASONS: reasons("Lost")},
                {REASONS: reasons("Lost", "Early"), ENTITY: "class Item { string Why() => Reasons.Early; }"}))


class ContractTests(Compared):
    def breaks(self, members: dict[str, str] | None) -> list[str]:
        name = "Common.Contracts.Sample.V1.Made"
        old = {name: {"Id": "required System.Guid", "Note": "System.String?"}}
        new = {} if members is None else {name: members}
        return self.names({SHAPES: json.dumps(old)}, {SHAPES: json.dumps(new)})

    def test_a_record_replaced_in_the_same_change_hides_nothing(self) -> None:
        made = "Common.Contracts.Sample.V1.Made"
        kept = {"Id": "required System.Guid", "Note": "System.String?"}
        self.assertEqual([f"{made} removed"], self.breaks(None))
        self.assertEqual([f"{made}.Note removed"], self.breaks({"Id": "required System.Guid"}))
        self.assertEqual(
            [f"{made}.Id required System.Guid -> required System.String"],
            self.breaks({**kept, "Id": "required System.String"}))
        self.assertEqual([f"{made}.New required"], self.breaks({**kept, "New": "required System.Int32"}))
        self.assertEqual([], self.breaks({**kept, "New": "System.Int32?"}))


class ProtoTests(Compared):
    PATH = f"{SERVICE}/Sample.Api/Protos/sample.proto"
    OLD = """syntax = "proto3";
package sample.v1; // message Not { string a = 1; }
service Items { rpc Get (Ask) returns (Answer); }
message Ask { repeated string id = 1; oneof by { string code = 2; } }
message Answer { message Line { int32 count = 1; } repeated Line lines = 1; }
enum Kind { NONE = 0; ONE = 1; }
"""

    def changed(self, old: str, new: str) -> list[str]:
        self.assertEqual(1, self.OLD.count(old))
        return self.names({self.PATH: self.OLD}, {self.PATH: self.OLD.replace(old, new)})

    def test_what_a_caller_still_sends_or_reads_is_refused(self) -> None:
        self.assertEqual(["sample.v1.Items.Get removed"], self.changed("rpc Get (Ask) returns (Answer);", ""))
        self.assertEqual(["sample.v1.Ask.1 repeated string -> string"], self.changed("repeated string", "string"))
        self.assertEqual(["sample.v1.Ask.2 removed"], self.changed("string code = 2;", ""))
        self.assertEqual(["sample.v1.Answer.Line.1 int32 -> int64"], self.changed("int32", "int64"))
        self.assertEqual(["sample.v1.Kind.1 removed"], self.changed("ONE = 1;", ""))

    def test_a_file_that_moved_is_no_change(self) -> None:
        elsewhere = self.PATH.replace("sample.proto", "items.proto")
        self.assertEqual([], self.names({self.PATH: self.OLD}, {self.PATH: None, elsewhere: self.OLD}))

    def test_an_addition_and_a_field_renamed_in_place_pass(self) -> None:
        self.assertEqual([], self.changed("string code = 2;", "string code = 2; string name = 3;"))
        self.assertEqual([], self.changed("string code = 2;", "string key = 2;"))
        self.assertEqual([], self.changed("ONE = 1;", "UN = 1;"))


class CommandTests(unittest.TestCase):
    """The two commands over a real repository."""

    def setUp(self) -> None:
        held = tempfile.TemporaryDirectory()
        self.addCleanup(held.cleanup)
        self.root = Path(held.name)
        self.git("init", "-q", "-b", "main")

    def git(self, *arguments: str) -> str:
        settings = ("user.name=t", "user.email=t@example.com", "core.autocrlf=false", "commit.gpgsign=false")
        return subprocess.run(
            ["git", "-C", str(self.root), *(part for each in settings for part in ("-c", each)), *arguments],
            check=True,
            capture_output=True,
            encoding="utf-8").stdout.strip()

    def commit(self, text: str, message: str = "m") -> str:
        path = self.root / SNAPSHOT
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)
        return self.git("rev-parse", "HEAD")

    def run_main(self, *arguments: str) -> tuple[int, str]:
        said = io.StringIO()
        with contextlib.redirect_stdout(said), contextlib.redirect_stderr(said):
            code = gate.main([*arguments, "--root", str(self.root)])
        return code, said.getvalue()

    def test_check_answers_by_its_exit(self) -> None:
        before = self.commit(snapshot(SchemaTests.COUNT))
        self.commit(snapshot())
        code, said = self.run_main("check", "--base", before)
        self.assertEqual(1, code)
        self.assertIn("schema Sample sample.Items.Count removed", said)
        self.assertIn(gate.EXPAND, said)
        self.assertEqual(0, self.run_main("check", "--base", "HEAD")[0])

    def test_what_cannot_be_read_is_no_pass(self) -> None:
        before = self.commit(snapshot())
        self.commit("partial class Nothing { }")
        self.assertEqual(2, self.run_main("check", "--base", before)[0])
        self.assertEqual(2, self.run_main("check", "--base", "nowhere")[0])
        code, said = self.run_main("history", "--since", before)
        self.assertEqual(2, code)
        self.assertIn(SNAPSHOT, said)

    def test_a_record_that_is_not_json_is_no_verdict(self) -> None:
        with self.assertRaisesRegex(gate.Refused, "contract-shapes.json"):
            gate.compare(Tree({SHAPES: "{}"}), Tree({SHAPES: "{"}))

    def test_history_judges_a_pull_request_as_one_push(self) -> None:
        start = self.commit(snapshot(SchemaTests.COUNT))
        self.commit(snapshot(), "feat: drop\n\nPR: #7")
        self.commit(snapshot(SchemaTests.COUNT), "fix: put back\n\nPR: #7")
        self.commit(snapshot(), "feat: drop\n\nPR: #8")
        code, said = self.run_main("history", "--since", start)
        self.assertEqual(0, code)
        self.assertNotIn("#7", said)
        self.assertIn("#8", said)
        self.assertIn("1 of 2 push(es) refused", said)


class CoverageTests(unittest.TestCase):
    """What the gate looks at in this repository, so a new service it cannot see is a red build."""

    @classmethod
    def setUpClass(cls) -> None:
        cls.head = gate.Revision(gate.ROOT, "HEAD")

    def test_every_context_has_a_snapshot_the_gate_reads_whole(self) -> None:
        contexts = {path.rpartition("/")[0] for path in self.head.paths(gate.MIGRATION)}
        found = self.head.read(self.head.paths(gate.SNAPSHOT))
        self.assertTrue(contexts)
        self.assertEqual(contexts, {path.rpartition("/")[0] for path in found})
        for path, source in found.items():
            with self.subTest(path):
                tables = gate.schema(source)
                mapped = set(re.findall(r'\.ToTable\("(\w+)"', source))
                self.assertEqual(mapped, {name.partition(".")[2] for name in tables})
                explicit = set(re.findall(r'\.HasColumnName\("([^"]+)"\)', source))
                self.assertLessEqual(explicit, {name for table in tables.values() for name in table.columns})
                self.assertEqual([], gate.schema_breaks("x", tables, tables, set()))

    def test_every_enum_a_column_stores_by_name_is_found(self) -> None:
        sources = self.head.read(self.head.paths(gate.SOURCE))
        owners = {gate.owner_of(path) for path, source in sources.items()
                  if path.endswith("Configuration.cs") and "HasConversion<string>()" in gate.without_comments(source)}
        self.assertTrue(owners)
        self.assertEqual(set(), owners - {owner for owner, _ in gate.vocabularies(sources)})
        for path, source in sources.items():
            told = gate.without_comments(source).count("HasConversion<string>()")
            with self.subTest(path):
                self.assertEqual(told, len(gate.STORED.findall(gate.without_comments(source))))

    def test_every_proto_and_every_contract_record_yields_names(self) -> None:
        protos = self.head.read(self.head.paths(gate.PROTO))
        self.assertTrue(protos)
        for path, source in protos.items():
            with self.subTest(path):
                self.assertEqual(
                    len(re.findall(r"^\s*rpc ", source, re.MULTILINE)),
                    sum(" -> " in what for what in gate.proto(source).values()))
        self.assertTrue(gate.shapes(self.head.read(self.head.paths(gate.SHAPES))))


if __name__ == "__main__":
    unittest.main()
