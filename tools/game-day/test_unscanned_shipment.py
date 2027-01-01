# Removed with: Shipping
"""The unscanned shipment's scenario against its runbook and source. No Docker.

    cd tools/game-day && py -3.14 -m unittest test_unscanned_shipment
"""

import re
import unittest

import harness
from test_refused_reads import Stack


class UnscannedShipment(unittest.TestCase):
    def test_unscanned_plants_a_booked_row_older_than_the_first_scan_age_and_not_due_for_a_poll(self):
        from scenarios import unscanned_shipment as module
        source = (harness.ROOT / "src/Services/Shipping/Shipping.Infrastructure/Observability/ShipmentStats.cs").read_text(
            encoding="utf-8")
        age_days = int(re.search(r"FirstScanAge = TimeSpan\.FromDays\((\d+)\)", source).group(1))
        plant = " ".join(module._PLANT.split())
        self.assertIn("N'Booked'", plant)
        self.assertGreater(
            int(re.search(r"DATEADD\(day, -(\d+), SYSDATETIMEOFFSET\(\)\)\);", plant).group(1)),
            age_days)
        self.assertRegex(plant, r"DATEADD\(day, 1, SYSDATETIMEOFFSET\(\)\), DATEADD\(day, -")
        stack = Stack()
        module.cause(stack.world)
        self.assertEqual("Shipping", stack.calls[0][1])

    def test_unscanned_first_step_needs_the_planted_row_in_the_second_query(self):
        from scenarios import unscanned_shipment as module
        row = f"{module.SHIPMENT_ID.upper()}|{module.SHIPMENT_ID.upper()}|crr_GAMEDAY|2026-10-06"
        self.assertTrue(module.first_step(Stack(sql_results=["NULL", row]).world)[0])
        self.assertFalse(module.first_step(Stack(sql_results=["NULL", ""]).world)[0])

    def test_unscanned_restore_deletes_by_id_and_nothing_wider(self):
        from scenarios import unscanned_shipment as module
        stack = Stack()
        module.restore(stack.world)
        self.assertEqual(f"DELETE FROM shipping.Shipments WHERE Id = '{module.SHIPMENT_ID}';", stack.calls[0][2])

    def test_unscanned_queries_are_the_runbooks(self):
        from scenarios import unscanned_shipment as module
        text = (harness.ROOT / "docs/runbooks/unscanned-shipment.md").read_text(encoding="utf-8")
        squash = lambda s: re.sub(r"\s+", "", s)
        self.assertIn(squash(module._LAST_SCAN), squash(text))
        self.assertIn(squash(module._UNSCANNED), squash(text))

    def test_unscanned_runbook_query_ages_by_the_gauges_first_scan_age(self):
        from scenarios import unscanned_shipment as module
        stats = harness.ROOT / "src/Services/Shipping/Shipping.Infrastructure/Observability/ShipmentStats.cs"
        age_days = re.search(r"FirstScanAge = TimeSpan.FromDays.(.+?).;", stats.read_text(encoding="utf-8")).group(1)
        self.assertIn(f"s.CreatedAt < DATEADD(day, -{age_days}, SYSDATETIMEOFFSET())", module._UNSCANNED)
        self.assertIn("s.NextPollAt IS NOT NULL", module._UNSCANNED)


if __name__ == "__main__":
    unittest.main()
