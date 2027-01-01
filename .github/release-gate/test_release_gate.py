"""The release gate's refusals, each beside the change it must let through, and its coverage of this repository."""

from __future__ import annotations

import contextlib
import io
import json
import re
import subprocess
import tempfile
import unittest
from collections.abc import Callable
from pathlib import Path

import release_gate as gate

SERVICE = "src/Services/Sample"
MIGRATIONS = f"{SERVICE}/Sample.Infrastructure/Persistence/Migrations"
SNAPSHOT = f"{MIGRATIONS}/SampleDbContextModelSnapshot.cs"
STATUS = f"{SERVICE}/Sample.Domain/Status.cs"
ENTITY = f"{SERVICE}/Sample.Domain/Item.cs"
MAPPING = f"{SERVICE}/Sample.Infrastructure/Persistence/ItemConfiguration.cs"
SHAPES = "tests/Contracts/Sample/contract-shapes.json"
OPENAPI = "tests/Sample.Api.Tests/openapi.json"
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


class HttpTests(Compared):
    """Each change to a document from the caller's side: what it sends may only widen, what it reads only narrow."""

    def document(self) -> dict:
        def schema(name: str) -> dict:
            return {
                "type": "object",
                "required": ["id", "count"],
                "properties": {
                    "id": {"type": "string", "format": "uuid"},
                    "count": {"type": "integer", "format": "int32"},
                    "note": {"type": ["null", "string"]},
                    "state": {"enum": ["Open", "Shut"]},
                    "parts": {"type": "array", "items": {"$ref": f"#/components/schemas/{name}"}}}}

        def content(name: str) -> dict:
            return {"content": {"application/json": {"schema": {"$ref": f"#/components/schemas/{name}"}}}}

        return {
            "paths": {"/v1/items/{id}": {"put": {
                "parameters": [
                    {"in": "path", "name": "id", "required": True, "schema": {"type": "string"}},
                    {"in": "query", "name": "take", "schema": {"type": "integer", "format": "int32"}}],
                "requestBody": {"required": True, **content("Ask")},
                "responses": {"200": content("Item"), "404": {"description": "Not Found"}}}}},
            "components": {"schemas": {"Item": schema("Item"), "Ask": schema("Ask")}}}

    def changed(self, change: Callable[[dict, dict, dict], object]) -> list[str]:
        """What `change` breaks, given the operation, the schema it is sent and the one it answers with."""
        new = self.document()
        schemas = new["components"]["schemas"]
        change(new["paths"]["/v1/items/{id}"]["put"], schemas["Ask"], schemas["Item"])
        return self.names({OPENAPI: json.dumps(self.document())}, {OPENAPI: json.dumps(new)})

    def test_an_operation_a_parameter_a_body_and_an_answer_taken_away_are_refused(self) -> None:
        self.assertEqual(
            ["PUT /v1/items/{id} removed"],
            self.names(
                {OPENAPI: json.dumps(self.document())},
                {OPENAPI: json.dumps({**self.document(), "paths": {}})}))
        self.assertEqual(
            ["PUT /v1/items/{id} query take removed"],
            self.changed(lambda put, _, __: put["parameters"].pop()))
        self.assertEqual(
            ["PUT /v1/items/{id} body removed"],
            self.changed(lambda put, _, __: put.pop("requestBody")))
        self.assertEqual(
            ["PUT /v1/items/{id} 200 removed"],
            self.changed(lambda put, _, __: put["responses"].update({"202": put["responses"].pop("200")})))
        self.assertEqual(
            ["PUT /v1/items/{id} 200 application/json removed"],
            self.changed(lambda put, _, __: put["responses"]["200"].pop("content")))
        self.assertEqual([], self.changed(lambda put, _, __: put["responses"].pop("404")))

    def test_what_a_caller_does_not_send_yet_may_not_be_required(self) -> None:
        added = {"in": "query", "name": "by", "schema": {"type": "string"}}
        self.assertEqual([], self.changed(lambda put, _, __: put["parameters"].append(added)))
        self.assertEqual(
            ["PUT /v1/items/{id} query by required"],
            self.changed(lambda put, _, __: put["parameters"].append({**added, "required": True})))
        self.assertEqual(
            ["PUT /v1/items/{id} query take required"],
            self.changed(lambda put, _, __: put["parameters"][1].update(required=True)))

        def new_member(_: dict, ask: dict, item: dict) -> None:
            for each in (ask, item):
                each["properties"]["extra"] = {"type": "string"}
                each["required"].append("extra")

        self.assertEqual(["sent Ask.extra required"], self.changed(new_member))

    def test_a_member_removed_is_refused_on_either_side(self) -> None:
        self.assertEqual(["sent Ask.note removed"], self.changed(lambda _, ask, __: ask["properties"].pop("note")))
        self.assertEqual(["read Item.note removed"], self.changed(lambda _, __, item: item["properties"].pop("note")))

    def test_a_schema_used_both_ways_breaks_once_a_side_by_two_names(self) -> None:
        old = json.loads(json.dumps(self.document()).replace("schemas/Ask", "schemas/Item"))
        new = json.loads(json.dumps(old))
        new["components"]["schemas"]["Item"]["properties"].pop("note")
        self.assertEqual(
            ["read Item.note removed", "sent Item.note removed"],
            self.names({OPENAPI: json.dumps(old)}, {OPENAPI: json.dumps(new)}))

    def test_null_and_absence_are_refused_where_the_other_side_does_not_expect_them(self) -> None:
        loose, strict = {"type": ["null", "integer"], "format": "int32"}, {"type": "string"}
        self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"].update(count=loose)))
        self.assertEqual(
            ["read Item.count may be null"],
            self.changed(lambda _, __, item: item["properties"].update(count=loose)))
        self.assertEqual([], self.changed(lambda _, __, item: item["properties"].update(note=strict)))
        self.assertEqual(
            ["sent Ask.note may not be null"],
            self.changed(lambda _, ask, __: ask["properties"].update(note=strict)))
        self.assertEqual([], self.changed(lambda _, ask, __: ask["required"].remove("count")))
        self.assertEqual(
            ["read Item.count may be absent"],
            self.changed(lambda _, __, item: item["required"].remove("count")))

    def test_a_null_among_values_with_no_type_is_a_null(self) -> None:
        values = {"enum": ["Open", "Shut", None]}
        either = {"oneOf": [{"type": "null"}, {"enum": ["Open", "Shut"]}]}
        for held in (values, either):
            with self.subTest(held):
                self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"].update(state=held)))
                self.assertEqual(
                    ["read Item.state may be null"],
                    self.changed(lambda _, __, item: item["properties"].update(state=held)))
        old, new = self.document(), self.document()
        old["components"]["schemas"]["Ask"]["properties"]["state"] = values
        self.assertEqual(
            ["sent Ask.state may not be null"],
            self.names({OPENAPI: json.dumps(old)}, {OPENAPI: json.dumps(new)}))

    def test_a_dictionary_that_opens_or_closes_is_refused_by_whoever_reads_it(self) -> None:
        counts = {"type": "object", "additionalProperties": {"type": "integer"}}
        for used, before, after, expected in (
            ("Ask", {"type": "object"}, {"type": "object", "additionalProperties": False}, 1),
            ("Item", {"type": "object"}, {"type": "object", "additionalProperties": False}, 0),
            ("Ask", {"type": "object"}, {"type": "object", "additionalProperties": {}}, 0),
            ("Item", {"type": "object", "additionalProperties": {}}, {"type": "object"}, 0),
            ("Ask", counts, {"type": "object"}, 0),
            ("Item", counts, {"type": "object"}, 1),
        ):
            with self.subTest(used=used, after=after):
                old, new = self.document(), self.document()
                old["components"]["schemas"][used]["properties"]["held"] = before
                new["components"]["schemas"][used]["properties"]["held"] = after
                self.assertEqual(
                    [f"{'sent' if used == 'Ask' else 'read'} {used}.held additionalProperties changed"] * expected,
                    self.names({OPENAPI: json.dumps(old)}, {OPENAPI: json.dumps(new)}))

    def test_a_reference_that_may_be_null_is_judged_where_it_is_used(self) -> None:
        held = {"oneOf": [{"type": "null"}, {"$ref": "#/components/schemas/Item"}]}
        self.assertEqual(
            ["read Item.parts[] may be null"],
            self.changed(lambda _, __, item: item["properties"]["parts"].update(items=held)))

    def test_a_type_may_widen_where_it_is_sent_and_narrow_where_it_is_read(self) -> None:
        long = {"type": "integer", "format": "int64"}
        self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"].update(count=long)))
        self.assertEqual(
            ["read Item.count integer int32 -> integer int64"],
            self.changed(lambda _, __, item: item["properties"].update(count=long)))
        text = {"type": "string"}
        self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"].update(id=text)))
        self.assertEqual(
            ["read Item.id string uuid -> string"],
            self.changed(lambda _, __, item: item["properties"].update(id=text)))
        self.assertEqual(
            ["sent Ask.count integer int32 -> string"],
            self.changed(lambda _, ask, __: ask["properties"].update(count=text)))

    def test_a_value_is_refused_by_whoever_does_not_know_it(self) -> None:
        more, fewer = {"enum": ["Open", "Shut", "Lost"]}, {"enum": ["Open"]}
        self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"].update(state=more)))
        self.assertEqual(
            ["read Item.state Lost answered"],
            self.changed(lambda _, __, item: item["properties"].update(state=more)))
        self.assertEqual([], self.changed(lambda _, __, item: item["properties"].update(state=fewer)))
        self.assertEqual(
            ["sent Ask.state Shut refused"],
            self.changed(lambda _, ask, __: ask["properties"].update(state=fewer)))

    def test_a_keyword_the_gate_does_not_know_is_compared_whole(self) -> None:
        self.assertEqual(
            ["sent Ask.id maxLength changed"],
            self.changed(lambda _, ask, __: ask["properties"]["id"].update(maxLength=9)))
        self.assertEqual([], self.changed(lambda _, ask, __: ask["properties"]["id"].update(description="An id")))
        self.assertEqual(
            ["sent Ask.count maximum changed"],
            self.changed(lambda _, ask, __: ask["properties"]["count"].update(format="int64", maximum=9)))
        self.assertEqual(
            [],
            self.changed(lambda _, ask, __: ask["properties"]["count"].update(
                type="number",
                format="double",
                pattern="x")))
        self.assertEqual(
            ["sent Ask.id pattern changed"],
            self.changed(lambda _, ask, __: ask["properties"].update(id={"type": "string", "pattern": "x"})))
        either = {"oneOf": [{"$ref": "#/components/schemas/Item"}, {"type": "string"}]}
        old, new = self.document(), self.document()
        for each in (old, new):
            each["components"]["schemas"]["Item"]["properties"]["title"] = {"type": "string"}
            each["paths"]["/v1/items/{id}"]["put"]["responses"]["200"]["content"]["application/json"] = {
                "schema": either}
        new["components"]["schemas"]["Item"]["properties"].pop("title")
        self.assertEqual(
            ["PUT /v1/items/{id} 200 oneOf changed"],
            self.names({OPENAPI: json.dumps(old)}, {OPENAPI: json.dumps(new)}))

    def test_a_name_no_caller_sends_may_change(self) -> None:
        new = json.dumps(self.document()).replace("{id}", "{key}").replace('"name": "id"', '"name": "key"')
        self.assertEqual(
            [],
            self.names(
                {OPENAPI: json.dumps(self.document())},
                {OPENAPI: new.replace("schemas/Item", "schemas/Thing").replace('"Item":', '"Thing":')}))

    def test_a_break_names_its_host_its_caller_and_the_order(self) -> None:
        new = self.document()
        new["components"]["schemas"]["Item"]["properties"].pop("note")
        found, _ = self.compared({OPENAPI: json.dumps(self.document())}, {OPENAPI: json.dumps(new)})
        self.assertEqual(
            [gate.Break(
                "http",
                "Sample.Api",
                "read Item.note removed",
                "a caller of PUT /v1/items/{id} still running reads it",
                gate.PROTOCOL)],
            found)

    def test_a_record_taken_away_is_refused_and_one_that_does_not_resolve_is_no_verdict(self) -> None:
        old = {OPENAPI: json.dumps(self.document())}
        self.assertEqual([f"{OPENAPI} removed"], self.names(old, {OPENAPI: None}))
        self.assertEqual([], self.names({}, old))
        for broken in ("{", json.dumps({**self.document(), "components": {}})):
            with self.subTest(broken), self.assertRaisesRegex(gate.Refused, "openapi.json"):
                self.names(old, {OPENAPI: broken})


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

    def test_an_excepted_break_passes_and_is_named(self) -> None:
        before = self.commit(snapshot(SchemaTests.COUNT))
        for path, text in (
            (ExceptionTests.ADR, "a stop"),
            (gate.RECORD, json.dumps([ExceptionTests.ENTRY]))
        ):
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            (self.root / path).write_text(text, encoding="utf-8")
        self.commit(snapshot(), "feat: drop\n\nPR: #7")
        code, said = self.run_main("check", "--base", before)
        self.assertEqual(0, code)
        self.assertIn("Count removed: excepted by ADR-900", said)
        self.assertIn("0 of 1 push(es) refused", self.run_main("history", "--since", before)[1])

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


class RolloutTests(unittest.TestCase):
    """What a roll is held to: what each installed release serves, and nothing of the services it does not roll."""

    SHARED = f"{SERVICE}/Sample.Worker"
    PEER = "src/Services/Other"
    PROTO = f"{SERVICE}/Sample.Api/Protos/stock.proto"
    PEER_SNAPSHOT = f"{PEER}/Other.Infrastructure/Persistence/Migrations/OtherDbContextModelSnapshot.cs"

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.git("init", "--quiet")
        for workload, source in {
            "sample-api": SERVICE,
            "sample-worker": self.SHARED,
            "other-api": self.PEER,
            "third-api": "src/Services/Third"
        }.items():
            self.write(f"{gate.DESCRIPTORS}/{workload}.json", json.dumps({"source": source}))
        self.first = self.commit({
            SNAPSHOT: snapshot(SchemaTests.COUNT),
            self.PEER_SNAPSHOT: snapshot(SchemaTests.COUNT).replace("Sample", "Other"),
            SHAPES: self.shapes(count="optional Int32"),
            f"{SERVICE}/Sample.Api/Maker.cs": "using Common.Contracts.Sample.V1;",
            f"{SERVICE}/Sample.Api/Sample.Api.csproj": '<Protobuf Include="Protos\\stock.proto" />',
            self.PROTO: self.proto("int32"),
            f"{self.PEER}/Other.Api/Reader.cs": "using Common.Contracts.Sample.V1;",
            f"{self.PEER}/Other.Api/Other.Api.csproj":
                '<Protobuf\n  Include="..\\..\\Sample\\Sample.Api\\Protos\\stock.proto" />',
            "src/Services/Third/Third.Api/Program.cs": "class Program { }"})

    @staticmethod
    def proto(type_: str) -> str:
        return f'syntax = "proto3";\nmessage Stock {{\n  {type_} count = 1;\n}}\n'

    @staticmethod
    def shapes(**members: str) -> str:
        return json.dumps({"Common.Contracts.Sample.V1.Made": members})

    def git(self, *arguments: str) -> str:
        return gate.git(
            self.root,
            "-c",
            "user.name=t",
            "-c",
            "user.email=t@t",
            "-c",
            "commit.gpgsign=false",
            *arguments)

    def write(self, path: str, text: str) -> None:
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_text(text, encoding="utf-8")

    def commit(self, files: dict[str, str]) -> str:
        for path, text in files.items():
            self.write(path, text)
        self.git("add", "--all")
        self.git("commit", "--quiet", "--message", "x")
        return self.git("rev-parse", "HEAD").strip()

    def roll(self, workload: str, head: str, **served: str) -> dict[str, list[str]]:
        peers = [(name.replace("_", "-"), commit) for name, commit in served.items()]
        return {beside.partition(" at ")[0]: [each.name for each in found]
                for beside, found in gate.rolled(self.root, workload, head, peers)}

    def test_a_roll_past_two_safe_releases_is_refused_beside_the_first(self) -> None:
        second = self.commit({SNAPSHOT: snapshot(SchemaTests.COUNT, SchemaTests.NAME.replace("IsRequired()", ""))})
        last = self.commit({SNAPSHOT: snapshot()})
        self.assertIn(
            "schema Sample sample.Items.Count removed",
            self.roll("sample-api", last, sample_api=self.first)["sample-api"])
        self.assertEqual({}, self.roll("sample-api", second, sample_api=self.first))

    def test_a_schema_binds_each_workload_on_it_and_no_other(self) -> None:
        last = self.commit({SNAPSHOT: snapshot()})
        self.assertEqual(
            {"sample-worker": ["schema Sample sample.Items.Count removed"]},
            self.roll("sample-api", last, sample_api=last, sample_worker=self.first, other_api=self.first))

    def test_what_another_service_changed_is_not_this_rolls(self) -> None:
        last = self.commit({self.PEER_SNAPSHOT: snapshot().replace("Sample", "Other")})
        self.assertEqual({}, self.roll("sample-api", last, sample_api=self.first, other_api=self.first))
        self.assertEqual(["other-api"], [*self.roll("other-api", last, sample_api=self.first, other_api=self.first)])

    def test_a_contract_and_a_proto_bind_the_releases_that_use_them_whichever_rolls_first(self) -> None:
        last = self.commit({SHAPES: self.shapes(), self.PROTO: self.proto("string")})
        broken = [
            "contract Sample Common.Contracts.Sample.V1.Made.count removed",
            "grpc Sample Stock.1 int32 -> string"]
        self.assertEqual(
            {"other-api": broken},
            self.roll("sample-api", last, other_api=self.first, third_api=self.first))
        self.assertEqual(
            {"sample-api": broken},
            self.roll("other-api", last, sample_api=self.first, third_api=self.first))

    def test_a_vocabulary_binds_the_releases_that_name_its_contracts_and_no_other(self) -> None:
        def reasons(text: str) -> str:
            return f'public static class Reasons {{ public const string Late = "{text}"; }}'

        before = self.commit({REASONS: reasons("late")})
        last = self.commit({REASONS: reasons("delayed")})
        served = {"sample_api": before, "other_api": before, "third_api": before}
        broken = ['value contracts Reasons.Late "late" -> "delayed"']
        self.assertEqual({"sample-api": broken, "other-api": broken}, self.roll("sample-api", last, **served))
        self.assertEqual({}, self.roll("third-api", last, **served))

    def test_a_building_block_enum_binds_the_service_that_stores_it(self) -> None:
        lane = "src/BuildingBlocks/Common.Application/Status.cs"
        columns = stored("Unused", "Status = Status.Late;")
        before = self.commit({
            lane: "public enum Status { Early, Late }",
            ENTITY: columns[ENTITY],
            MAPPING: columns[MAPPING]})
        last = self.commit({lane: "public enum Status { Early }"})
        self.assertEqual(["sample-api"], [*self.roll("sample-api", last, sample_api=before)])
        self.assertEqual({}, self.roll("third-api", last, third_api=before))

    def test_an_http_answer_binds_the_release_whose_code_names_its_route(self) -> None:
        def document(imported: str, read: str) -> str:
            def answer(type_: str) -> dict:
                schema = {"type": "object", "required": ["count"], "properties": {"count": {"type": type_}}}
                return {"get": {"responses": {"200": {"content": {"application/json": {"schema": schema}}}}}}

            return json.dumps({"paths": {
                "/v1/sample/imports/stock": answer(imported),
                "/v1/sample/items": answer(read)}})

        before = self.commit({
            OPENAPI: document("integer", "integer"),
            f"{self.PEER}/Other.Api/Endpoints.cs":
                'app.MapGroup("/v1/sample/items").MapGet(\n    "v1/sample/items", Read);',
            f"{self.PEER}/Other.Infrastructure/Imports.cs": 'const string Route = "v1/sample/imports";'})
        uncalled = self.commit({OPENAPI: document("integer", "string")})
        self.assertEqual({}, self.roll("sample-api", uncalled, other_api=before, third_api=before))
        last = self.commit({OPENAPI: document("string", "string")})
        for workload, peer in (("sample-api", "other_api"), ("other-api", "sample_api")):
            with self.subTest(rolled=workload):
                found = self.roll(workload, last, **{peer: before, "third_api": before})
                self.assertEqual([peer.replace("_", "-")], [*found])
                self.assertIn("/v1/sample/imports/stock", " ".join(found[peer.replace("_", "-")]))

    def test_a_contract_or_a_proto_its_owner_takes_away_whole_still_binds_who_uses_it(self) -> None:
        last = self.commit({
            SHAPES: "{}",
            f"{SERVICE}/Sample.Api/Maker.cs": "class Maker { }",
            f"{SERVICE}/Sample.Api/Sample.Api.csproj": "<Project />",
            self.PROTO: ""})
        kinds = {each.split()[0] for each in self.roll("sample-api", last, other_api=self.first)["other-api"]}
        self.assertEqual({"contract", "grpc"}, kinds)
        self.assertEqual({}, self.roll("sample-api", last, third_api=self.first))

    def test_a_later_roll_is_not_refused_beside_a_release_that_no_longer_uses_what_was_removed(self) -> None:
        moved = self.commit({
            f"{self.PEER}/Other.Api/Reader.cs": "class Reader { }",
            f"{self.PEER}/Other.Api/Other.Api.csproj": "<Project />"})
        last = self.commit({SHAPES: "{}", self.PROTO: self.proto("string")})
        self.assertEqual({}, self.roll("sample-api", last, other_api=moved))

    def test_a_project_that_compiles_a_proto_no_revision_holds_is_no_pass(self) -> None:
        last = self.commit({f"{self.PEER}/Other.Api/Other.Api.csproj": '<Protobuf Include="$(Protos)a.proto" />'})
        with self.assertRaisesRegex(gate.Refused, "a.proto"):
            self.roll("other-api", last, sample_api=self.first)

    def test_a_rollback_is_asked_whether_it_can_live_on_what_was_rolled(self) -> None:
        grown = self.commit({SNAPSHOT: snapshot(SchemaTests.COUNT, SchemaTests.NAME.replace("IsRequired()", ""))})
        self.assertEqual({}, self.roll("sample-api", self.first, sample_api=grown))
        dropped = self.commit({SNAPSHOT: snapshot(SchemaTests.NAME)})
        self.assertEqual(
            ["schema Sample sample.Items.Count removed"],
            [each for each in self.roll("sample-api", self.first, sample_api=dropped)["sample-api"] if "Count" in each])

    def test_what_cannot_be_compared_is_no_pass(self) -> None:
        said = io.StringIO()
        with contextlib.redirect_stdout(said), contextlib.redirect_stderr(said):
            for served in (
                ["sample-api=nowhere"],
                ["other-api=HEAD"],
                ["sample-api"],
                ["sample-api=HEAD", "gone-api=HEAD"]
            ):
                with self.subTest(served):
                    named = [part for each in served for part in ("--served", each)]
                    self.assertEqual(
                        2,
                        gate.main(
                            [
                                "rollout",
                                "--root",
                                str(self.root),
                                "--workload",
                                "sample-api",
                                "--head",
                                "HEAD",
                                *named]))
            self.assertEqual(
                0,
                gate.main(
                    [
                        "rollout",
                        "--root",
                        str(self.root),
                        "--workload",
                        "sample-api",
                        "--head",
                        "HEAD",
                        "--served",
                        "sample-api=HEAD"]))


class ExceptionTests(Compared):
    """ADR-440's clauses 5 to 7: one entry, one break, in the change that makes it."""

    ADR = "docs/backend-architecture/adr/ADR-900-a-stop.md"
    ENTRY = {
        "breaks": "schema Sample sample.Items.Count removed",
        "adr": "ADR-900",
        "approved": "https://github.com/o/r/issues/7#issuecomment-1"}
    BEFORE = {SNAPSHOT: snapshot(SchemaTests.COUNT, SchemaTests.NAME), ADR: ""}

    def settle(self, new: str, *entries: object, before: tuple[object, ...] = ()) -> tuple[list[str], list[str]]:
        old = Tree({**self.BEFORE, gate.RECORD: json.dumps(before)})
        after = Tree({**self.BEFORE, SNAPSHOT: new, gate.RECORD: json.dumps([*before, *entries])})
        found, let = gate.settled(gate.compare(old, after)[0], old, after)
        return [each.name for each in found], [each.breaks for each in let]

    def test_an_entry_lets_its_one_break_through(self) -> None:
        self.assertEqual(([], [self.ENTRY["breaks"]]), self.settle(snapshot(SchemaTests.NAME), self.ENTRY))
        self.assertEqual(
            (["schema Sample sample.Items.Name removed"], [self.ENTRY["breaks"]]),
            self.settle(snapshot(), self.ENTRY))

    def test_an_entry_an_earlier_change_made_lets_nothing_through(self) -> None:
        dropped = snapshot(SchemaTests.NAME)
        self.assertEqual(([self.ENTRY["breaks"]], []), self.settle(dropped, before=(self.ENTRY,)))
        self.assertEqual(
            ([], [self.ENTRY["breaks"]]),
            self.settle(dropped, {**self.ENTRY, "approved": "https://github.com/o/r/pull/8"}, before=(self.ENTRY,)))

    def test_an_entry_for_no_break_the_change_makes_is_refused(self) -> None:
        for breaks in ("schema Sample sample.Items.Size removed", "schema Sample", ""):
            with self.subTest(breaks):
                refused, let = self.settle(snapshot(SchemaTests.NAME), {**self.ENTRY, "breaks": breaks})
                self.assertEqual([self.ENTRY["breaks"], f"record exceptions entry for `{breaks}`"], refused)
                self.assertEqual([], let)

    def test_an_entry_that_is_not_whole_is_no_verdict(self) -> None:
        for entry in (
            {"breaks": self.ENTRY["breaks"], "adr": "ADR-900"},
            {**self.ENTRY, "service": "Sample"},
            {**self.ENTRY, "adr": "ADR-901"},
            {**self.ENTRY, "approved": "the owner said so"},
            {**self.ENTRY, "approved": None},
            "schema Sample sample.Items.Count removed"
        ):
            with self.subTest(entry), self.assertRaisesRegex(gate.Refused, "exceptions.json"):
                self.settle(snapshot(SchemaTests.NAME), entry)
        with self.assertRaisesRegex(gate.Refused, "exceptions.json"):
            gate.recorded(Tree({gate.RECORD: "{}"}))

    def test_a_revision_from_before_the_record_has_no_entry(self) -> None:
        self.assertEqual([], gate.recorded(Tree(self.BEFORE)))


class CoverageTests(unittest.TestCase):
    """What the gate looks at in this repository, so a new service it cannot see is a red build."""

    @classmethod
    def setUpClass(cls) -> None:
        cls.head = gate.Revision(gate.ROOT, "HEAD")

    def test_the_record_is_where_the_gate_reads_it_and_whole(self) -> None:
        self.assertTrue(gate.RECORD in self.head.blobs, gate.RECORD)
        gate.recorded(self.head)

    def test_every_deployable_is_rolled_with_a_folder_that_holds_its_source(self) -> None:
        workloads = [path.stem for path in (gate.ROOT / gate.DESCRIPTORS).glob("*.json")]
        self.assertTrue(workloads)
        units = {gate.unit_of(gate.ROOT, workload) for workload in workloads}
        for unit in units:
            with self.subTest(unit):
                self.assertTrue(any(path.startswith(f"{unit}/") for path in self.head.blobs))
        # What a removed service left for the peers that still compile it is in no unit (ADR-443, ADR-459).
        contracts = "src/BuildingBlocks/Common.Contracts"
        for path in (*self.head.paths(gate.SNAPSHOT), *self.head.paths(gate.PROTO)):
            with self.subTest(path):
                self.assertTrue(any(path.startswith(f"{unit}/") for unit in (*units, f"{contracts}/Protos")))
        names = {unit.rpartition("/")[2] for unit in units}
        kept = {found[1] for path in self.head.blobs if (found := re.match(rf"{contracts}/(\w+)/V\d", path))} - {
            path.split("/")[2] for path in self.head.blobs if path.startswith("src/Services/")}
        self.assertLessEqual({path.split("/")[-2] for path in self.head.paths(gate.SHAPES)}, names | kept)
        self.assertLessEqual({path.split("/")[1].partition(".")[0] for path in self.head.paths(gate.OPENAPI)}, names)

    def test_every_proto_a_project_compiles_and_every_contract_is_found_in_an_image(self) -> None:
        units = {gate.unit_of(gate.ROOT, path.stem) for path in (gate.ROOT / gate.DESCRIPTORS).glob("*.json")}
        images = [gate.Image(self.head, unit) for unit in sorted(units)]
        projects = self.head.read([path for path in self.head.blobs if re.match(r"src/.*\.csproj$", path)])
        for path, source in projects.items():
            with self.subTest(path):
                self.assertEqual(source.count("<Protobuf"), len(gate.LINKED.findall(source)))
        self.assertEqual(set(self.head.paths(gate.PROTO)), {path for image in images for path in image.protos})
        self.assertLessEqual(
            {name.rpartition(".")[0] for name in gate.shapes(self.head.read(self.head.paths(gate.SHAPES)))},
            {name for image in images for name in image.namespaces})

    def test_the_rollout_asks_before_its_first_change_to_the_cluster(self) -> None:
        workflow = (gate.ROOT / ".github" / "workflows" / "deploy.yml").read_text(encoding="utf-8")
        said = "\n".join(line for line in workflow.splitlines() if not line.lstrip().startswith("#"))
        asked = said.index("release_gate.py rollout ")
        changes = [found.start() for found in re.finditer(r"\b(?:helm upgrade|kubectl (?:patch|scale|delete))\b", said)]
        self.assertTrue(changes)
        self.assertLess(asked, min(changes))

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
        # A platform with every service removed has neither (ADR-459), so each is compared with what the tree holds.
        protos = self.head.read(self.head.paths(gate.PROTO))
        records = self.head.read(self.head.paths(gate.SHAPES))
        self.assertEqual(set(protos), {path for path in self.head.blobs if path.endswith(".proto")})
        self.assertEqual(set(records), {path for path in self.head.blobs if path.endswith("/contract-shapes.json")})
        for path, source in protos.items():
            with self.subTest(path):
                self.assertEqual(
                    len(re.findall(r"^\s*rpc ", source, re.MULTILINE)),
                    sum(" -> " in what for what in gate.proto(source).values()))
        self.assertEqual(bool(gate.shapes(records)), bool(records))

    def test_every_host_that_serves_a_document_records_it_and_every_record_is_read_whole(self) -> None:
        serving = {path.split("/")[-2] for path, source in self.head.read(self.head.paths(gate.SOURCE)).items()
                   if ".MapOpenApi()" in gate.without_comments(source)}
        records = self.head.read(self.head.paths(gate.OPENAPI))
        self.assertEqual(set(records), {path for path in self.head.blobs if path.endswith("/openapi.json")})
        self.assertEqual({f"tests/{host}.Tests/openapi.json" for host in serving}, set(records))
        self.assertEqual(any(gate.Http.operations(json.loads(text)) for text in records.values()), bool(records))
        for path, text in records.items():
            with self.subTest(path):
                document = json.loads(text)
                told = sum(verb in gate.VERBS for item in document["paths"].values() for verb in item)
                self.assertEqual(told, len(gate.Http.operations(document)))
                self.assertEqual([], gate.Http("x", document, document).breaks())
                # The record is the host's only while its suite compares the two.
                suite = [other for other in self.head.blobs if other.startswith(path.rpartition("/")[0] + "/")
                         and other.endswith(".cs")]
                self.assertTrue(any("OpenApiRecord.Stale(" in source for source in self.head.read(suite).values()))


if __name__ == "__main__":
    unittest.main()
