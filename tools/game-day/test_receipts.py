# Removed with: Payments, Receipts
"""The Receipts scenarios against the runbooks, the rules and the sources they quote. No Docker.

    cd tools/game-day && py -3.14 -m unittest test_receipts
"""

import re
import unittest

import harness
from scenarios import receipt_failed as failed
from scenarios import receipt_overdue as overdue
from test_payments import World, rule, runbook, squash

INFRASTRUCTURE = harness.ROOT / "src" / "Services" / "Receipts" / "Receipts.Infrastructure"


def source(*parts):
    return INFRASTRUCTURE.joinpath(*parts).read_text(encoding="utf-8")


def table(name):
    """Every column the model gives one table, and those an insert may not leave out."""
    model = source("Persistence", "Migrations", "ReceiptsDbContextModelSnapshot.cs")
    before = model.split(f'.ToTable("{name}", "receipts")', 1)[0]
    entity = before[max(before.rfind(".Entity("), before.rfind(".OwnsMany(")):]
    columns, required = set(), set()
    for kind, body in re.findall(r"\.Property<([^>]+)>\((.*?);", entity, re.S):
        named = re.search(r'\.HasColumnName\("(\w+)"\)', body) or re.match(r'"(\w+)"', body)
        columns.add(named.group(1))
        nullable = kind.endswith("?") or (kind == "string" and ".IsRequired()" not in body)
        if not nullable and "HasDefaultValue" not in body:
            required.add(named.group(1))
    return columns, required


def planted(sql):
    return {name: {column.strip() for column in columns.split(",")}
            for name, columns in re.findall(r"INSERT INTO receipts\.(\w+)\s+\(([\w, \n]+)\)\s+VALUES", sql)}


class Plants(unittest.TestCase):
    def test_every_planted_column_is_one_its_table_has_and_none_required_is_left_out(self):
        # The migration alone defaults Attempts, and the server writes RowVersion.
        for module, tables in ((overdue, {"Orders", "Receipts"}), (failed, {"Orders", "OrderLines", "Receipts"})):
            inserts = planted(module._PLANT)
            self.assertEqual(tables, set(inserts))
            for name, columns in inserts.items():
                with self.subTest(module.RUNBOOK, table=name):
                    has, required = table(name)
                    self.assertLessEqual(columns, has)
                    self.assertLessEqual(required - {"Attempts", "RowVersion"}, columns)

    def test_no_two_plants_share_an_id_and_each_removes_its_own_alone(self):
        self.assertEqual(
            5,
            len({overdue.ORDER_ID, overdue.SALE_ID, overdue.REFUND_RECEIPT_ID, failed.ORDER_ID, failed.RECEIPT_ID}))
        for module in (overdue, failed):
            deletes = re.findall(r"DELETE FROM ([\w.]+) WHERE (\w+) = '([0-9a-f-]+)';", module._REMOVE)
            self.assertEqual(
                [("receipts.Receipts", "OrderId", module.ORDER_ID), ("receipts.Orders", "OrderId", module.ORDER_ID)],
                deletes)

    def test_the_queries_are_the_runbooks(self):
        self.assertIn(squash(overdue._OVERDUE), squash(runbook(overdue.RUNBOOK)))
        self.assertIn(squash(failed._FAILED), squash(runbook(failed.RUNBOOK)))


class Overdue(unittest.TestCase):
    def test_the_plant_is_past_the_options_age_and_the_query_names_it(self):
        options = source("Fiscal", "FiscalOptions.cs")
        days = int(re.search(r"GiveUpAge \{ get; init; \} = TimeSpan\.FromDays\((\d+)\);", options).group(1))
        self.assertIn("OverdueAge => GiveUpAge / 2;", options)
        self.assertGreater(overdue.AGE_HOURS, days * 12)
        self.assertIn(f"DATEADD(hour, -{days * 12}, SYSDATETIMEOFFSET())", overdue._OVERDUE)

    def test_the_gauge_is_the_rules_and_the_log_lines_the_runbooks(self):
        metrics = source("Observability", "ReceiptMetrics.cs")
        self.assertIn('"receipts.overdue"', metrics)
        self.assertIn("(receipts_overdue) > 0", rule(overdue.ALERT))
        issuer = source("Fiscal", "ReceiptIssuer.cs")
        for line, text in (
            ("Overdue-receipt gauge read failed", metrics),
            ("was not issued yet", issuer),
            ("Issuing receipts failed", issuer)
        ):
            with self.subTest(line):
                self.assertIn(line, text)
                self.assertIn(line, runbook(overdue.RUNBOOK))

    def test_the_first_step_needs_the_planted_refund_behind_a_failed_sale(self):
        row = (f"{overdue.REFUND_RECEIPT_ID.upper()}|{overdue.ORDER_ID.upper()}|Refund|2026-12-22|NULL|0|2026-12-22|"
               "Abandoned")
        self.assertTrue(overdue.first_step(World(sql=row).world)[0])
        self.assertFalse(overdue.first_step(World(sql=row.replace("Abandoned", "Issued")).world)[0])
        self.assertFalse(overdue.first_step(World(sql="").world)[0])


class Failed(unittest.TestCase):
    def test_the_rule_counts_the_two_ends_with_no_receipt_of_the_counter_the_worker_records(self):
        metrics = source("Fiscal", "FiscalMetrics.cs")
        tags = dict(re.findall(r'ReceiptState\.(\w+) => "(\w+)"', metrics))
        self.assertEqual({"Issued", "Refused", "Abandoned"}, set(tags))
        self.assertEqual(
            {f"{tags['Refused']}|{tags['Abandoned']}"},
            set(re.findall(r'receipts_ended_total\{outcome=~"([\w|]+)"', rule(failed.ALERT))))
        self.assertIn('"receipts.ended"', metrics)

    def test_the_product_is_one_the_simulator_refuses_for_the_reason(self):
        mapping = (harness.ROOT / "deploy/compose/receipt-simulator/mappings/refused.json").read_text(encoding="utf-8")
        self.assertIn("SIM-REFUSED", mapping)
        self.assertIn(failed.REASON, mapping)
        self.assertTrue(failed.PRODUCT.startswith("SIM-REFUSED"))

    def test_the_plant_is_one_transaction_and_restore_takes_the_review_too(self):
        stack = World()
        failed.cause(stack.world)
        failed.restore(stack.world)
        (database, plant), _, review = stack.sent
        self.assertEqual("Receipts", database)
        self.assertRegex(plant, r"(?s)^SET XACT_ABORT ON; BEGIN TRANSACTION;.*COMMIT;$")
        self.assertEqual(
            ("Ordering", f"DELETE FROM ordering.OrderReviews WHERE OrderId = '{failed.ORDER_ID}';"),
            review)

    def test_the_first_step_needs_the_planted_receipt_refused_for_the_simulators_reason(self):
        row = f"{failed.ORDER_ID.upper()}|{failed.RECEIPT_ID.upper()}|Sale|Refused|{failed.REASON}|42.1000|EUR|2026"
        self.assertTrue(failed.first_step(World(sql=row).world)[0])
        self.assertFalse(failed.first_step(World(sql=row.replace("Refused", "Abandoned")).world)[0])
        self.assertFalse(failed.first_step(World(sql="").world)[0])


if __name__ == "__main__":
    unittest.main()
