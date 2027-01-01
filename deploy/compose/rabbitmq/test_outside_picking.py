# Removed with: Ordering
"""The account of a picking service outside the platform, whose queue is Ordering's (ADR-338)."""

from __future__ import annotations

import json
import unittest
from unittest import mock

from test_check_permissions import OutsideThePlatform, gate, permission


class APickingServiceOutsideThePlatform(OutsideThePlatform):
    """An adopter's picking service: the queue that takes its two commands, and no other of Ordering's (ADR-338)."""

    EXAMPLE = "outside-picking.json"
    HELD_AS = "PICKING_EXAMPLE"
    USER = "picking-svc"
    WHY = "sending a picking service's commands"

    def named(self, name: str) -> dict:
        """Renamed by its own names alone, since the queue it sends to holds the same word."""
        text = json.dumps(self.example()).replace('"picking-svc"', f'"{name}-svc"').replace("(picking-", f"({name}-")
        return json.loads(text)

    def test_the_example_renamed_passes(self):
        self.assertEqual([], self.judge(self.example()))
        self.assertEqual([], self.judge(self.named("warehouse"), self.named("field-sales")))

    def test_the_example_is_judged_with_no_file_given(self):
        failures = self.judged_unasked()
        self.assertTrue(any(f.startswith(f"{self.USER}: write COVERS") for f in failures), failures)

    def test_the_example_logs_nobody_in(self):
        self.assertEqual([""], [user["password_hash"] for user in self.example()["users"]])

    def test_the_part_is_owed_whole(self):
        for verb in ("configure", "write"):
            with self.subTest(verb):
                definitions = self.example()
                entry = permission(definitions, self.USER)
                self.assertIn(f"|{gate.PICKING}$", entry[verb], "the case, not the gate")
                entry[verb] = entry[verb].replace(f"|{gate.PICKING}$", "")
                self.assertEqual(
                    [f"{self.USER}: {verb} does not cover `{gate.PICKING}`, which {self.WHY} takes"],
                    self.judge(definitions))

    def test_a_grant_past_it_is_refused(self):
        cases = [
            ("read", f"^{gate.PICKING}$", gate.PICKING),
            ("write", f"^{gate.PICKING}", f"{gate.PICKING}_delay"),
            ("configure", f"^{gate.PICKING}", f"{gate.PICKING}_delay"),
            ("write", "^ordering-commands$", "ordering-commands"),
            ("write", "-commands$", "inventory-commands"),
            ("write", r"^Common\.Contracts\.Ordering\.V2:AmendOrder$", "Common.Contracts.Ordering.V2:AmendOrder"),
        ]
        for verb, alternative, resource in cases:
            with self.subTest(verb=verb, alternative=alternative):
                failures = self.widened(verb, alternative)
                self.assertEqual(
                    [f"{self.USER}: {verb} COVERS `{resource}`, which nothing the grant is for takes"],
                    failures)

    def test_another_part_takes_it_beside_its_own(self):
        definitions = json.loads(gate.OUTSIDE_EXAMPLE.read_text(encoding="utf-8"))
        entry = permission(definitions, "loyalty-svc")
        for verb in ("configure", "write"):
            entry[verb] = entry[verb].replace("^(loyalty-|", f"^(loyalty-|{gate.PICKING}$|")
        self.assertEqual([], self.judge(definitions))

    def test_the_example_goes_with_the_queue_and_not_before(self):
        absent = mock.patch.object(gate, "PICKING_EXAMPLE", gate.HERE / "no-such-picking.json")
        removed = mock.patch.object(gate, "PICKING", "no-such-commands")
        with absent:
            failures = self.judge()
        self.assertEqual(1, len(failures), failures)
        self.assertIn("no-such-picking.json: cannot be read as a definitions file", failures[0])
        with absent, removed:
            self.assertEqual([], self.judge())

    def test_a_renamed_queue_is_refused_rather_than_unread(self):
        # The constant and the example still name the queue, and no source does.
        def renamed(directory: Path) -> tuple[set[str], set[str]]:
            sends, consumes = original(directory)
            return sends, {"ordering-picks" if queue == gate.PICKING else queue for queue in consumes}

        original = gate.sends_and_consumes
        with mock.patch.object(gate, "sends_and_consumes", renamed):
            failures = self.judge()
        self.assertEqual(1, len(failures), failures)
        self.assertIn(
            f"{self.EXAMPLE}: {self.USER} sends a picking service's commands, and no source declares "
            f"`{gate.PICKING}`",
            failures[0])


if __name__ == "__main__":
    unittest.main()
