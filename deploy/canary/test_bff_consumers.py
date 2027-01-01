# Removed with the last of: Ordering, Privacy
"""What the plan owes a BFF that consumes, asked apart since it hears nothing without these services (ADR-457)."""

from __future__ import annotations

import json
import unittest

import csharp_sources
import descriptor_model
import repo_gate


class BffConsumerTests(unittest.TestCase):
    def setUp(self) -> None:
        self.document = descriptor_model.load_plan()
        self.workloads = descriptor_model.entries(self.document["workloads"])

    def test_the_bff_is_read_as_a_consumer_and_declares_both_signals(self) -> None:
        self.assertTrue(csharp_sources.has_consumers(self.workloads["web-bff"]["serviceName"]))
        self.assertEqual(set(self.workloads["web-bff"]["signals"]), {"http", "consume"})

    def test_a_consumer_service_declaring_no_consume_signal_is_named(self) -> None:
        document = json.loads(json.dumps(self.document))
        document["workloads"]["web-bff"]["signals"] = ["http"]

        failures = repo_gate.check(document)

        self.assertTrue(any("web-bff" in f and "consume" in f for f in failures), failures)

    def test_an_argued_exemption_is_accepted(self) -> None:
        """The assistant release's is a shipped one, and the plan passing is the proof."""
        self.assertIn("consumeExemption", self.workloads["web-bff-assistant"])
        self.assertEqual(repo_gate.check(self.document), [])


if __name__ == "__main__":
    unittest.main()
