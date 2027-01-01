# Removed with: Ordering, Privacy
"""The account of an erasure responder outside the platform, whose queue is Privacy's (ADR-273)."""

from __future__ import annotations

import json
import unittest
from unittest import mock

from test_check_permissions import OutsideThePlatform, gate, permission


class AResponderOutsideThePlatform(OutsideThePlatform):
    """An adopter's holder of personal data: the grant to answer an erasure request, and nothing more (ADR-273)."""

    EXAMPLE = "outside-responder.json"
    HELD_AS = "RESPONDER_EXAMPLE"

    def test_the_example_renamed_passes(self):
        self.assertEqual([], self.judge(self.example()))
        self.assertEqual([], self.judge(self.named("rewards"), self.named("field-sales")))

    def test_the_example_is_judged_with_no_file_given(self):
        failures = self.judged_unasked()
        self.assertTrue(any(f.startswith(f"{self.USER}: write COVERS") for f in failures), failures)

    def test_the_example_logs_nobody_in(self):
        self.assertEqual([""], [user["password_hash"] for user in self.example()["users"]])

    def test_each_part_of_the_grant_is_owed(self):
        cases = [
            ("configure", "|privacy-completions$", "privacy-completions"),
            ("write", "|privacy-completions$", "privacy-completions"),
            ("write", "loyalty-|", "loyalty-privacy"),
            ("write", "|MassTransit:", "MassTransit:Fault"),
            ("read", "|PersonalDataDeleteRequested)$", "Common.Contracts.Privacy.V1:PersonalDataDeleteRequested"),
            ("read", "ReceiveFault$|", "MassTransit:ReceiveFault"),
            (
                "read",
                "|PersonalDataDeleteRequested)--",
                "MassTransit:Fault--Common.Contracts.Privacy.V1:PersonalDataDeleteRequested--"),
        ]
        for verb, cut, resource in cases:
            with self.subTest(verb=verb, resource=resource):
                definitions = self.example()
                entry = permission(definitions, self.USER)
                self.assertIn(cut, entry[verb], "the case, not the gate")
                kept = ")" + cut.rpartition(")")[2] if ")" in cut else ""
                entry[verb] = entry[verb].replace(cut, kept, 1)
                failures = self.judge(definitions)
                self.assertTrue(
                    any(f.startswith(f"{self.USER}: {verb} does not cover `{resource}`, ") for f in failures),
                    failures)

    def test_the_close_is_owed_as_the_request_is(self):
        definitions = json.loads(json.dumps(self.example()).replace("PersonalDataDeleteClosed|", ""))
        self.assertNotEqual(self.example(), definitions, "the case, not the gate")
        close = "Common.Contracts.Privacy.V1:PersonalDataDeleteClosed"
        self.assertEqual(
            [f"{self.USER}: {verb} does not cover `{resource}`, which answering an erasure request takes"
             for verb, resource in (("configure", close), ("read", close), ("read", f"MassTransit:Fault--{close}--"))],
            self.judge(definitions))

    def test_a_workers_holder_hears_the_workers_request(self):
        customer, worker = gate.ERASURE_REQUESTS
        text = json.dumps(self.example())
        self.assertEqual([], self.judge(json.loads(text.replace(customer, worker))))
        self.assertEqual([], self.judge(json.loads(text.replace(customer, f"{customer}|{worker}"))))

    def test_hearing_a_workers_request_is_answering_it(self):
        event = f"{gate.PRIVACY_CONTRACTS}{gate.ERASURE_REQUESTS[1]}"
        definitions = self.example()
        permission(definitions, self.USER).update(
            configure=f"^(loyalty-|MassTransit:|{event}$)",
            write="^(loyalty-|MassTransit:)",
            read=f"^(loyalty-|MassTransit:ReceiveFault$|{event}$|MassTransit:Fault--{event}--$)")
        failures = self.judge(definitions)
        for verb, resource in (
            ("write", "privacy-completions"),
            ("read", f"{gate.PRIVACY_CONTRACTS}{gate.ERASURE_CLOSE}")
        ):
            self.assertIn(
                f"{self.USER}: {verb} does not cover `{resource}`, which answering an erasure request takes",
                failures)
        self.assertFalse(any(f"`{gate.PRIVACY_CONTRACTS}{gate.ERASURE_REQUESTS[0]}`" in f for f in failures), failures)

    def test_a_grant_past_it_is_refused(self):
        cases = [
            ("read", "^privacy-completions$", "privacy-completions"),
            ("write", "^privacy-completions", "privacy-completions_delay"),
            ("write", "^ordering-commands$", "ordering-commands"),
            ("configure", "^ordering-commands$", "ordering-commands"),
            (
                "write",
                r"^Common\.Contracts\.Privacy\.V1:PersonalDataDeleteRequested$",
                "Common.Contracts.Privacy.V1:PersonalDataDeleteRequested"),
            ("write", r"^Common\.Contracts\.Ordering\.V2:OrderPlaced$", "Common.Contracts.Ordering.V2:OrderPlaced"),
            (
                "read",
                r"V1:PersonalDataDeleteCompleted--$",
                "MassTransit:Fault--Common.Contracts.Privacy.V1:PersonalDataDeleteCompleted--"),
            ("read", "^MassTransit:Fault$", "MassTransit:Fault"),
            ("write", "^amq.default$", "amq.default"),
            ("read", "-privacy$", "bff-privacy"),
            ("write", r"^Ordering\.Infrastructure\.Messaging:", "Ordering.Infrastructure.Messaging:"),
        ]
        for verb, alternative, resource in cases:
            with self.subTest(verb=verb, alternative=alternative):
                failures = self.widened(verb, alternative)
                self.assertEqual(1, len(failures), failures)
                self.assertTrue(failures[0].startswith(f"{self.USER}: {verb} COVERS `{resource}"), failures)

    def test_a_name_inside_an_account_already_there(self):
        for name in ("ordering", "ordering-archive"):
            with self.subTest(name=name):
                failures = self.judge(self.named(name))
                self.assertTrue(any("`ordering-` are one prefix" in f for f in failures), failures)

    def test_two_responders_on_one_prefix(self):
        for first, second in (("field", "field-sales"), ("field-sales", "field"), ("field", "field")):
            with self.subTest(first=first, second=second):
                failures = self.judge(self.named(first), self.named(second))
                self.assertTrue(any("are one prefix" in f for f in failures), failures)

    def test_a_grant_on_another_responders_queues(self):
        for verb in ("configure", "write", "read"):
            for alternative in ("^rewards-", "^rewards-privacy$"):
                wide = self.example()
                entry = permission(wide, self.USER)
                entry[verb] = f"{entry[verb]}|{alternative}"
                for files in ((wide, self.named("rewards")), (self.named("rewards"), wide)):
                    with self.subTest(verb=verb, alternative=alternative, first=files[0]["users"][0]["name"]):
                        failures = self.judge(*files)
                        self.assertEqual(1, len(failures), failures)
                        self.assertTrue(failures[0].startswith(f"{self.USER}: {verb} COVERS `rewards-"), failures)

    def test_an_account_not_named_for_a_responder(self):
        for name in ("Loyalty", "1loyalty", "loyal_ty"):
            with self.subTest(name=name):
                failures = self.judge(self.named(name))
                self.assertTrue(any(f"{name}-svc: is not `<service>-svc`" in f for f in failures), failures)

    def test_a_tag(self):
        definitions = self.example()
        definitions["users"][0]["tags"] = ["administrator"]
        self.assertEqual(
            [f"{self.USER}: carries tags ['administrator'], and a service needs none"],
            self.judge(definitions))

    def test_an_account_and_its_grant_go_together(self):
        for key in ("users", "permissions"):
            with self.subTest(key=key):
                definitions = self.example()
                definitions[key] = []
                failures = self.judge(definitions)
                self.assertTrue(
                    any(f"{self.USER} has an account or a grant and not both" in f for f in failures),
                    failures)

    def test_a_file_that_declares_nobody_or_is_no_json(self):
        self.assertIn("outside-0.json: declares no account", self.judge({"vhosts": [{"name": "/"}]}))
        self.assertTrue(any("cannot be read as a definitions file" in f for f in self.judge("{")))

    def test_a_binding_beside_the_account(self):
        definitions = self.example()
        definitions["bindings"] = [{"source": "privacy-completions", "destination": "loyalty-privacy"}]
        failures = self.judge(definitions)
        self.assertTrue(any(f.startswith("outside-0.json: `bindings` is not empty") for f in failures), failures)

    def test_the_example_goes_with_privacy_and_not_before(self):
        absent = mock.patch.object(gate, "RESPONDER_EXAMPLE", gate.HERE / "no-such-responder.json")
        with absent:
            failures = self.judge()
        self.assertEqual(1, len(failures), failures)
        self.assertIn("no-such-responder.json: cannot be read as a definitions file", failures[0])
        # As the tool leaves it: no source answers, the example is gone and the other has lost that part.
        other = mock.patch.object(gate, "OUTSIDE_EXAMPLE", gate.HERE / "no-such-service.json")
        with other, mock.patch.object(gate, "COMPLETIONS", "no-such-completions"):
            failures = self.judge()
            self.assertIn(
                f"{self.EXAMPLE}: {self.USER} answers erasure requests, and no source declares "
                "['no-such-completions']",
                failures[1])
            with absent:
                self.assertEqual(failures[:1], self.judge())

    def test_a_renamed_contract_is_refused_rather_than_unread(self):
        with mock.patch.object(gate, "ERASURE_REQUESTS", ("PersonalDataEraseRequested",)):
            failures = self.judge()
        self.assertTrue(any("no source declares ['PersonalDataEraseRequested']" in f for f in failures), failures)


if __name__ == "__main__":
    unittest.main()
