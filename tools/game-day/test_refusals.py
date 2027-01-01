# Removed with: Notifications, Shipping
"""The refused-read scenarios of an address and of a contact, against doubles. No Docker.

    cd tools/game-day && py -3.14 -m unittest test_refusals
"""

import json
import re
import unittest

import harness
from test_refused_reads import Stack


class Refusals(unittest.TestCase):
    """address_refused and contact_refused are one shape over two grants."""

    def modules(self):
        from scenarios import address_refused, contact_refused
        return [address_refused, contact_refused]

    def test_each_takes_the_grant_restarts_the_worker_then_orders_and_never_the_other_way_round(self):
        for module in self.modules():
            with self.subTest(module.RUNBOOK):
                stack = Stack(held=[module.GRANT.role])
                module.cause(stack.world)
                self.assertEqual([], stack.keycloak.held, "the grant was not taken")
                steps = [call for call in stack.calls if call[0] in ("revoke", "restart", "place")]
                self.assertEqual(
                    [("revoke",), ("restart", module.WORKER), ("place",)],
                    steps,
                    "the order must meet a token issued after the revoke")

    def test_each_restore_gives_the_grant_back_reads_it_back_and_restarts_the_worker(self):
        for module in self.modules():
            with self.subTest(module.RUNBOOK):
                stack = Stack()
                module.restore(stack.world)
                self.assertEqual([module.GRANT.role], stack.keycloak.held)
                self.assertEqual([("grant",), ("restart", module.WORKER)], stack.calls)

    def test_a_restore_restarts_a_worker_that_is_down_and_leaves_one_that_is_up_alone(self):
        for module in self.modules():
            for running in (False, True):
                with self.subTest(module.RUNBOOK, running=running):
                    stack = Stack(held=[module.GRANT.role], running=running)
                    module.restore(stack.world)
                    self.assertEqual(
                        [] if running else [("restart", module.WORKER)],
                        [call for call in stack.calls if call[0] == "restart"])

    def test_a_restore_that_leaves_a_wider_grant_is_an_error_and_not_a_pass(self):
        for module in self.modules():
            with self.subTest(module.RUNBOOK):
                with self.assertRaises(harness.GameDayError):
                    module.restore(Stack(held=["something-wider"]).world)

    def test_each_restore_is_safe_after_a_cause_that_never_ran(self):
        for module in self.modules():
            with self.subTest(module.RUNBOOK):
                stack = Stack()
                module.restore(stack.world)
                module.restore(stack.world)
                self.assertEqual(sorted(set(stack.keycloak.held)), sorted(set([module.GRANT.role])))

    def test_each_settle_is_the_rules_window(self):
        for module in self.modules():
            self.assertEqual(30 * 60, module.SETTLE.signal_seconds)

    def test_each_grant_is_the_realm_exports_one(self):
        realm = json.loads((harness.ROOT / "deploy/compose/keycloak/realm-export.json").read_text(encoding="utf-8"))
        accounts = {user["username"]: user.get("clientRoles", {}) for user in realm["users"]}
        for module in self.modules():
            with self.subTest(module.RUNBOOK):
                self.assertEqual({module.GRANT.client: [module.GRANT.role]}, accounts[module.GRANT.account])

    def test_the_address_first_step_needs_the_lost_role_in_the_exception_and_the_other_rows_do_not_pass(self):
        from scenarios import address_refused as module
        line = "Fulfilment pass for shipment 1 on order 2 failed; the row backs off."
        lost = (line, "The realm issued this host 0 permission(s) where ADR-052 names exactly one.")
        self.assertTrue(module.first_step(Stack(loki=[lost]).world)[0])
        other = (line, "The realm did not issue this host a usable token.")
        self.assertFalse(module.first_step(Stack(loki=[other]).world)[0])
        self.assertFalse(module.first_step(Stack(loki=[("Tracking pass failed; the row backs off.", lost[1])]).world)[0])
        self.assertFalse(module.first_step(Stack(loki=[]).world)[0])
        self.assertIn("stdout is empty", module.first_step(Stack(loki=[lost]).world)[1])
        self.assertNotIn("stdout is empty", module.first_step(Stack(loki=[lost], stdout="x").world)[1])

    def test_the_contact_first_step_needs_the_lost_role_in_the_exception_and_the_other_rows_do_not_pass(self):
        from scenarios import contact_refused as module
        line = "The contact read for notification 1 on order 2 was refused over this host's credential; the row backs off."
        lost = (line, "The realm issued 0 realm-management role(s) where ADR-052 names 3.")
        self.assertTrue(module.first_step(Stack(loki=[lost]).world)[0])
        self.assertFalse(module.first_step(Stack(loki=[(line, "did not issue this host a usable token")]).world)[0])
        self.assertFalse(module.first_step(Stack(loki=[]).world)[0])

    def test_the_exception_filter_reaches_loki_as_a_literal_pattern(self):
        from scenarios import address_refused as module
        stack = Stack(loki=[("Fulfilment pass for shipment 1 on order 2 failed; the row backs off.", "x")])
        module.first_step(stack.world)
        sent = [call[2] for call in stack.calls if call[0] == "loki" and call[2]]
        self.assertEqual([r"permission\(s\) where ADR-052 names exactly one"], sent)

    def test_the_line_templates_are_the_workers_own(self):
        from scenarios import address_refused, contact_refused
        fulfilment = (harness.ROOT / "src/Services/Shipping/Shipping.Infrastructure/Fulfilment/FulfilmentWorker.cs").read_text(
            encoding="utf-8")
        self.assertIn(
            "Fulfilment pass for shipment {ShipmentId} on order {OrderId} failed; the row backs off.",
            fulfilment)
        self.assertTrue(re.search(
            address_refused.PASS_FAILED,
            "Fulfilment pass for shipment 1 on order 2 failed; the row backs off."))
        send = " ".join((harness.ROOT / "src/Services/Notifications/Notifications.Infrastructure/Delivery/SendWorker.cs")
                        .read_text(encoding="utf-8").replace('"', " ").split())
        self.assertIn(
            "The contact read for notification {NotificationId} on order {OrderId} was refused over this host's",
            send)
        self.assertTrue(re.search(
            contact_refused.CONTACT_REFUSED,
            "The contact read for notification 1 on order 2 was refused over this host's credential; the row"))

    def test_the_contact_cause_forgets_the_stored_contacts_in_the_notifications_database_first(self):
        from scenarios import contact_refused as module
        stack = Stack(held=[module.GRANT.role])
        module.cause(stack.world)
        self.assertEqual(("sql", "Notifications", "DELETE FROM notifications.ContactRecords;"), stack.calls[0])

    def test_the_log_wording_and_the_exception_rows_are_the_runbooks_and_the_sources(self):
        from scenarios import address_refused, contact_refused
        for module, runbook in ((address_refused, "address-refused.md"), (contact_refused, "contact-refused.md")):
            with self.subTest(runbook):
                text = (harness.ROOT / "docs" / "runbooks" / runbook).read_text(encoding="utf-8")
                self.assertIn(module.CAUSE_MESSAGE, text)
                self.assertIn(module.GRANT.role, text)


if __name__ == "__main__":
    unittest.main()
