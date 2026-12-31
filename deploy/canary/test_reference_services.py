# Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Privacy, Shipping
"""What the plan says of the reference services, asked apart so that the rest of the suite stands without them."""

from __future__ import annotations

import unittest

import csharp_sources
import descriptor_model
import repo_gate
import workflow_reads

PUSH_DELIVERIES = "d17636c3b91b4dca35aec83ddd6455aaf4604d1f"
SMS_DELIVERIES = "afbe8bb5ef0a449cf192670e85ba02f088eee2d9"
SMS_FALLBACK = "1eee6183dedbe312f0da1eefca8dea08d32e6f1b"
SUBJECT_KIND = "f11dbe77257bf1bdf79f98a9e9b444833e045270"
LINE_TAX = "1c9a97f933ad5efe04da137fb68cba684087e290"
DELIVERY_CHARGE = "84af0d359a61d9a92ebb278eaa168ff46e11b44d"
PRICING_SERVICE = "6ef744f6da49ef0edfd870616f0895390766b425"


class ReferenceServiceTests(unittest.TestCase):
    def setUp(self) -> None:
        self.plan = descriptor_model.load_plan()
        self.workloads = descriptor_model.entries(self.plan["workloads"])

    def test_the_consumer_scan_finds_the_services_that_consume(self) -> None:
        for name in ("inventory-api", "ordering-api", "catalog-api", "payments-api"):
            self.assertTrue(csharp_sources.has_consumers(self.workloads[name]["serviceName"]), name)

    def test_the_saga_scan_finds_ordering_alone(self) -> None:
        """Ordering's fulfilment saga is the one state machine, and a scan that found none would let it off."""
        found = {name for name, entry in self.workloads.items() if csharp_sources.has_sagas(entry["serviceName"])}

        self.assertEqual({"ordering-api"}, found)

    def test_every_service_declares_a_signal_it_actually_receives(self) -> None:
        """Inventory is the sharp case: its HTTP surface is the admin route, and its commands and events arrive on
        the broker, so HTTP alone judges none of its work."""
        declared = {name: set(entry["signals"]) for name, entry in self.workloads.items()}

        self.assertEqual(declared["inventory-api"], {"consume"})
        self.assertEqual(declared["payments-api"], {"consume"})
        self.assertEqual(declared["ordering-api"], {"http", "consume", "saga"})
        self.assertEqual(declared["catalog-api"], {"http"})

    def test_the_reconciliation_worker_is_the_one_release_nothing_judges(self) -> None:
        """ADR-250: nothing arrives at it, so no rung could judge it, and it never climbs one."""
        self.assertIn("offLadder", self.workloads["payments-worker"])
        ladder = [case.split() for case in workflow_reads.smoke_cases(self.plan["workloads"])]

        self.assertEqual(["payments-worker"], [c[0] for c in ladder if c[1:] == ["ladder", "unjudged"]])
        self.assertEqual([], [f for f in repo_gate.check(self.plan) if "workloads.payments-worker" in f])

    def test_the_plan_names_the_worker_as_the_api_host_s_migrator(self) -> None:
        cases = workflow_reads.smoke_cases(self.plan["workloads"])

        self.assertIn("notifications-api migratedBy notifications", cases)
        self.assertIn("notifications-api database yes", cases)
        self.assertIn("notifications-api migrator no", cases)

    def test_smoke_cases_print_a_required_value_and_a_worker_s_host(self) -> None:
        cases = workflow_reads.smoke_cases(self.plan["workloads"])

        self.assertIn("payments overlay paymentProvider.baseUrl=https://psp.example.invalid/", cases)
        self.assertIn("notifications host Notifications.Worker", cases)

    def test_a_service_pulls_its_host_and_its_migrator(self) -> None:
        self.assertEqual(
            {"api": "catalog-api", "migrator": "catalog-migrator"},
            descriptor_model.workload_images("catalog-api", self.plan))
        self.assertEqual(
            {"api": "shipping-worker", "migrator": "shipping-migrator"},
            descriptor_model.workload_images("shipping", self.plan))

    def test_notifications_two_releases_and_the_bff_share_what_a_customer_is_told(self) -> None:
        self.assertEqual(
            [("notifications-api", "jurisdiction.required"), ("web-bff", "push.apps")],
            descriptor_model.shared_values("notifications", self.plan))
        self.assertEqual(
            [("notifications", "jurisdiction.required")],
            descriptor_model.shared_values("notifications-api", self.plan))
        self.assertIn(("notifications", "push.apps"), descriptor_model.shared_values("web-bff", self.plan))

    def test_payments_two_releases_are_held_to_one_set_of_channels(self) -> None:
        """ADR-125: a channel only the API is given is one the worker's reconciliation cannot ask."""
        keys = [f"paymentProvider.{key}" for key in ("apiKeySecretRef", "baseUrl", "channels", "defaultChannel")]

        self.assertEqual(
            [("payments-worker", key) for key in keys],
            descriptor_model.shared_values("payments-api", self.plan))
        self.assertEqual(
            [("payments-api", key) for key in keys],
            descriptor_model.shared_values("payments-worker", self.plan))

    def test_each_shipped_key_waits_on_the_last_commit_of_its_deliveries(self) -> None:
        self.assertEqual(
            [
                ("push.apps", PUSH_DELIVERIES),
                ("sms.baseUrl", SMS_DELIVERIES),
                ("sms.fallback.baseUrl", SMS_FALLBACK),
            ],
            descriptor_model.empty_until("notifications", self.plan))
        self.assertEqual(
            [("privacy.workerResponders", SUBJECT_KIND)],
            descriptor_model.empty_until("privacy-api", self.plan))
        self.assertEqual(
            [
                ("jurisdiction.tax.rates", LINE_TAX),
                ("pricing.delivery.charges", DELIVERY_CHARGE),
                ("pricing.service.baseUrl", PRICING_SERVICE),
            ],
            descriptor_model.empty_until("ordering-api", self.plan))


if __name__ == "__main__":
    unittest.main()
