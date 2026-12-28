#!/usr/bin/env python3
"""The broker permission gate's own suite.

**Every case here is a mutation, and that is the point.** A gate observed only
green is one nobody has established is looking at anything — this repository's
most-repeated failure — and this one guards an authorisation boundary
(ADR-036), so the cases that matter are the ones where it must go RED.

The mutations are the ones that were run by hand while building it, plus the
one Copilot found on PR #160 that none of them covered. Pinning them is the
difference between a negative somebody performed once and a negative the build
performs.

**It mutates a parsed copy of the real `definitions.json` rather than a
fixture.** A hand-written double is a second specification, and a gate tested
against one agrees with itself: the file this asserts on is the file that
ships, so a permission genuinely removed from the real broker fails here too.

    py -3.14 -m unittest discover -s deploy/compose/rabbitmq
"""

from __future__ import annotations

import copy
import importlib.util
import json
import re
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent

_spec = importlib.util.spec_from_file_location("check_permissions", HERE / "check_permissions.py")
gate = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(gate)


def run_against(definitions: dict) -> list[str]:
    """Run the gate with `definitions.json` replaced, and return its failures.

    The module keeps `failures` as a module-level list and reads the file
    through `read`, so both are swapped for the call and restored after — the
    gate itself is untouched, which is what keeps these cases about its logic
    rather than about a copy of it.
    """
    original_read = gate.read
    original_failures = gate.failures
    payload = json.dumps(definitions)

    def fake_read(path: Path) -> str:
        if Path(path) == gate.DEFINITIONS:
            return payload
        return original_read(path)

    gate.read = fake_read
    gate.failures = []
    try:
        gate.main()
        return list(gate.failures)
    finally:
        gate.read = original_read
        gate.failures = original_failures


# The whole chain check 6 looks for. A planted fragment that stops at the
# constructor is refused for want of the context whichever way the scan goes,
# so a case built on one would pass without exercising the mask at all.
CHAIN = ("new ImageFromDockerfileBuilder()"
         ".WithDockerfileDirectory(BrokerContextPath())")


# Where a case plants a fixture; the text comes from the tree, whichever file holds it.
PLANTED = "Planted.TestSupport"


def mapping_text() -> str:
    """The first file the gate finds that maps the broker's configuration."""
    for path in gate.broker_fixtures():
        text = path.read_text(encoding="utf-8")
        if "WithResourceMapping(" in text:
            return text
    raise AssertionError("no broker fixture maps the configuration: the case, not the gate")


def stock_half() -> str:
    """That fixture with any image build cut, so only the stock route is left."""
    text = mapping_text()
    start = text.find("new ImageFromDockerfileBuilder()")
    if start < 0:
        return text
    return text[:start] + "null" + text[text.index(";", start):]


def run_over_fixtures(files: dict[str, str], dockerfile: str = "") -> list[str]:
    """Run check 6 with the fixture set replaced, and return its failures.

    Keyed by the directory under `tests/`, so a case reads as the tree it
    describes. Everything else the check opens is the real file, and the
    Dockerfile is the one that ships unless a case passes its own: a COPY
    genuinely moved fails here too.
    """
    original_read = gate.read
    original_failures = gate.failures
    original_fixtures = gate.broker_fixtures
    paths = {
        gate.TESTS / name / "ServiceFixture.cs": text
        for name, text in files.items()
    }
    fixtures = sorted(paths)
    if dockerfile:
        paths[gate.DOCKERFILE] = dockerfile

    def fake_read(path: Path) -> str:
        if Path(path) in paths:
            return paths[Path(path)]
        return original_read(path)

    gate.read = fake_read
    gate.broker_fixtures = lambda: fixtures
    gate.failures = []
    try:
        gate.check_fixture_matches_dockerfile()
        return list(gate.failures)
    finally:
        gate.read = original_read
        gate.broker_fixtures = original_fixtures
        gate.failures = original_failures


def real() -> dict:
    return json.loads((HERE / "definitions.json").read_text(encoding="utf-8"))


def permission(definitions: dict, user: str) -> dict:
    return next(e for e in definitions["permissions"] if e["user"] == user)


class TheGateIsLookingAtSomething(unittest.TestCase):
    """The subject, before any case that relies on it."""

    def test_the_real_definitions_pass(self):
        # The positive control. Every mutation below is only evidence because
        # this one is green: a gate that failed on everything would "catch"
        # each case while proving nothing.
        self.assertEqual([], run_against(real()))

    def test_the_repository_declares_the_services_these_cases_name(self):
        # An anti-vacuity floor of the kind check 6 applies to the gate's own
        # parsers. If these accounts ever stop existing, every case below
        # mutates a user nobody has and passes for the wrong reason.
        users = {u["name"] for u in real()["users"]}
        self.assertIn("catalog-svc", users)
        self.assertIn("ordering-svc", users)


class ARequiredGrantRemoved(unittest.TestCase):
    def test_a_peer_queue_only_the_code_knows_about(self):
        # `payments-commands` is reached by no test and by no running broker —
        # the saga never gets that far without an Inventory service — so it is
        # derived from Endpoints.cs. This is the case that proves the gate
        # reads the source rather than a topology capture.
        definitions = real()
        entry = permission(definitions, "ordering-svc")
        for verb in ("configure", "write", "read"):
            entry[verb] = entry[verb].replace("|payments-commands", "")

        failures = run_against(definitions)
        self.assertTrue(
            any("payments-commands" in f for f in failures),
            f"the gate accepted a missing grant for a queue Endpoints.cs names: {failures}")

    def test_a_queue_the_services_own_endpoints_address(self):
        definitions = real()
        entry = permission(definitions, "ordering-svc")
        entry["read"] = r"^(inventory-commands|payments-commands|Common\.Contracts|MassTransit:)"

        failures = run_against(definitions)
        self.assertTrue(
            any("which its own Endpoints addresses" in f for f in failures),
            f"the gate accepted a service that cannot read its own queues: {failures}")

    def test_a_name_masstransit_derives_from_a_receive_endpoint(self):
        # Every sent and received queue stays covered, so check 1 has nothing to say:
        # only check 2 can notice the one derived name the grant leaves out.
        omitted = "ordering-stock-events_error"
        _, consumes = gate.sends_and_consumes(gate.messaging_dirs()["Ordering"])
        covered = [n for queue in sorted(consumes) for n in sorted(gate.derived_names(queue)) if n != omitted]
        self.assertIn(omitted, {n for queue in consumes for n in gate.derived_names(queue)})
        definitions = real()
        entry = permission(definitions, "ordering-svc")
        for verb in ("configure", "write", "read"):
            entry[verb] = entry[verb].replace("ordering-|", "|".join(re.escape(n) + "$" for n in covered) + "|", 1)

        failures = run_against(definitions)

        self.assertEqual(
            sorted(failures),
            sorted(f"ordering-svc: {verb} does not cover `{omitted}`, derived from its receive endpoint "
                   "`ordering-stock-events`" for verb in ("configure", "write", "read")))

    def test_the_framework_fault_exchange(self):
        # A service that cannot publish a fault fails INTO the silence §13.6's
        # error-queue alert exists to break.
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        for verb in ("configure", "write"):
            entry[verb] = entry[verb].replace("|MassTransit:", "")

        failures = run_against(definitions)
        self.assertTrue(
            any("MassTransit:ReceiveFault" in f for f in failures),
            f"the gate accepted a service that cannot report a fault: {failures}")


class AForbiddenGrantAdded(unittest.TestCase):
    """#44's property. Each of these is the exploit, re-opened one way."""

    def test_a_peer_s_command_endpoint(self):
        # Widens the real grant rather than replacing it, so catalog-svc's own
        # receive endpoint stays covered and check 2 does not fail first.
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        entry["write"] = entry["write"].replace("|MassTransit:", "|MassTransit:|ordering-")

        failures = run_against(definitions)
        self.assertTrue(
            any("ordering-commands" in f for f in failures),
            f"the gate accepted broker write access to a peer's command queue: {failures}")

    def test_another_context_s_contracts(self):
        # Removes only the owned-contract alternative, so `catalog-` survives
        # and check 2 still finds its own receive endpoint covered.
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        entry["write"] = entry["write"].replace(r"Common\.Contracts(\.Catalog\.V1:|:)", r"Common\.Contracts")

        failures = run_against(definitions)
        self.assertTrue(
            any("Common.Contracts.Ordering.V1:" in f for f in failures),
            f"the gate accepted a service that can forge a peer's events: {failures}")

    def test_a_peer_s_private_messaging_vocabulary(self):
        # COPILOT FOUND THIS ON PR #160 AND NOTHING ELSE HERE COVERED IT.
        # `Common.Contracts` is the published half; §9.6's `*Expired` timeouts
        # live in the service's own Messaging namespace, and a peer able to
        # write them can forge a saga timeout. Every other case above passed
        # while this one did not exist.
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        entry["write"] = entry["write"].rstrip(")") + r"|Ordering\.Infrastructure\.Messaging:)"

        failures = run_against(definitions)
        self.assertTrue(
            any("Ordering.Infrastructure.Messaging:" in f for f in failures),
            f"the gate accepted a peer that can forge a saga timeout: {failures}")


class AForbiddenGrantNamedExactly(unittest.TestCase):
    """A write naming one real foreign resource, which an invented probe name cannot match."""

    def catalog_write_with(self, alternative: str) -> list[str]:
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        entry["write"] = entry["write"].replace("|MassTransit:)", f"|MassTransit:|{alternative})")
        self.assertIn(alternative, entry["write"], "the case, not the gate")
        return run_against(definitions)

    def test_one_peer_event_exchange(self):
        failures = self.catalog_write_with(r"Common\.Contracts\.Ordering\.V2:OrderPlaced")
        self.assertTrue(any("write COVERS `Common.Contracts.Ordering.V2:OrderPlaced`" in f for f in failures), failures)

    def test_one_peer_saga_timeout(self):
        failures = self.catalog_write_with(r"Ordering\.Infrastructure\.Messaging:PaymentAuthorisationExpired")
        self.assertTrue(
            any("write COVERS `Ordering.Infrastructure.Messaging:PaymentAuthorisationExpired`" in f
                for f in failures),
            failures)

    def test_one_peer_delay_exchange(self):
        # The delay exchange republishes into the peer's queue after the delay.
        failures = self.catalog_write_with("inventory-commands_delay")
        self.assertTrue(any("write COVERS `inventory-commands_delay`" in f for f in failures), failures)

    def test_every_delay_exchange(self):
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        entry["write"] = entry["write"] + "|_delay$"
        failures = run_against(definitions)
        self.assertTrue(any("catalog-svc: write COVERS `inventory-commands_delay`" in f for f in failures), failures)

    def test_a_sent_to_peer_queue_reached_past_its_name(self):
        # Ordering is owed `inventory-commands` itself; unanchored, the grant reaches its dead letters too.
        definitions = real()
        entry = permission(definitions, "ordering-svc")
        for verb in ("configure", "write", "read"):
            self.assertIn("inventory-commands$", entry[verb], "the case, not the gate")
            entry[verb] = entry[verb].replace("inventory-commands$", "inventory-commands")
        failures = run_against(definitions)
        for verb in ("configure", "write", "read"):
            self.assertTrue(
                any(f"ordering-svc: {verb} COVERS `inventory-commands_" in f for f in failures),
                (verb, failures))

    def test_a_peer_command_endpoint_read_or_configured(self):
        for verb in ("configure", "read"):
            with self.subTest(verb=verb):
                definitions = real()
                entry = permission(definitions, "catalog-svc")
                entry[verb] = entry[verb].replace("|MassTransit:", "|ordering-|MassTransit:", 1)
                self.assertIn("|ordering-", entry[verb], "the case, not the gate")
                failures = run_against(definitions)
                self.assertTrue(any(f"catalog-svc: {verb} COVERS `ordering-commands`" in f for f in failures), failures)

    def test_a_service_grant_reaching_a_built_in_exchange(self):
        # The default exchange delivers to any queue by name, and no other probe names it, so a literal escapes.
        for verb in ("configure", "write", "read"):
            for exchange in gate.BUILT_IN_EXCHANGES:
                with self.subTest(verb=verb, exchange=exchange):
                    definitions = real()
                    entry = permission(definitions, "ordering-svc")
                    entry[verb] = f"{entry[verb]}|^{re.escape(exchange)}$"
                    failures = run_against(definitions)
                    self.assertTrue(
                        any(f"ordering-svc: {verb} COVERS `{exchange}`, a built-in exchange" in f for f in failures),
                        failures)

    def test_the_real_grants_cover_no_built_in_exchange(self):
        permissions = {e["user"]: e for e in real()["permissions"]}
        for user, entry in permissions.items():
            for verb in ("configure", "write", "read"):
                with self.subTest(user=user, verb=verb):
                    self.assertIsNone(gate.first_covered(entry[verb], gate.BUILT_IN_EXCHANGES))

    def test_the_operator_on_one_peer_event_exchange(self):
        definitions = real()
        entry = permission(definitions, gate.OPERATOR)
        entry["write"] = entry["write"] + r"|^Common\.Contracts\.Ordering\.V2:OrderPlaced$"
        failures = run_against(definitions)
        self.assertTrue(
            any(f"{gate.OPERATOR}: write COVERS `Common.Contracts.Ordering.V2:OrderPlaced`" in f
                for f in failures),
            failures)

    def test_the_probes_are_the_names_the_source_declares(self):
        # The subject: names read from the tree, not a list beside it.
        directories = gate.messaging_dirs()
        names = gate.declared_names([
            *gate.CONTRACTS.rglob("*.cs"),
            *(path for directory in directories.values() for path in directory.glob("*.cs"))])
        self.assertIn("OrderPlaced", names["Common.Contracts.Ordering.V2:"])
        self.assertIn("PaymentAuthorisationExpired", names["Ordering.Infrastructure.Messaging:"])

    def test_a_nested_message_is_probed_by_the_name_masstransit_gives_it(self):
        text = ("namespace Probe.Messaging;\n\n"
                "public static class Outer\n{\n"
                "    private static string S() => \"{\";\n"
                "    public sealed record Inner(int Value);\n"
                "    public sealed class Middle\n    {\n        public sealed record Deepest;\n    }\n"
                "    private protected sealed record Hidden;\n"
                "    internal new readonly ref struct Shadowed { }\n"
                "}\n\n"
                "[Serializable] public sealed record Tagged;\n"
                "[JsonDerivedType(typeof(Tagged[]))] public sealed record Bracketed;\n"
                "public sealed record After(string Value)\n{\n    public int Size { get; init; }\n}\n")
        self.assertEqual(
            {
                "Outer",
                "Outer-Inner",
                "Outer-Middle",
                "Outer-Middle-Deepest",
                "Outer-Hidden",
                "Outer-Shadowed",
                "Tagged",
                "Bracketed",
                "After"},
            gate.type_names(text))

    def test_a_pattern_that_reads_no_type_is_refused(self):
        original = gate.TYPE_DECLARATION
        gate.TYPE_DECLARATION = re.compile(r"(?!)")
        try:
            failures = run_against(real())
        finally:
            gate.TYPE_DECLARATION = original
        self.assertTrue(
            any("`Common.Contracts.Ordering.V1:` declares no type the pattern can read" in f
                for f in failures),
            failures)


def run_with_sources(definitions: dict, old: str, new: str, under: str = "") -> list[str]:
    """`run_against`, with every Messaging source the gate reads under one path rewritten one way."""
    original_read = gate.read
    gate.read = lambda path: original_read(path).replace(old, new) \
        if Path(path).suffix == ".cs" and under in Path(path).as_posix() else original_read(path)
    try:
        return run_against(definitions)
    finally:
        gate.read = original_read


class ASendToAPeerExchangeBindsNothing(unittest.TestCase):
    """Privacy's queue is sent to by six holders, and a holder able to consume it swallows the others' answers."""

    HOLDERS = "bff-svc, notifications-svc, ordering-svc, payments-svc, receipts-svc, shipping-svc"

    def test_the_holders_send_by_exchange(self):
        found = {name: gate.exchange_sends(path) for name, path in gate.messaging_dirs().items()}
        self.assertEqual(
            {"BFF", "Notifications", "Ordering", "Payments", "Receipts", "Shipping"},
            {name for name, held in found.items() if "privacy-completions" in held})

    def test_the_read_before_the_change_is_refused(self):
        definitions = real()
        entry = permission(definitions, "payments-svc")
        entry["read"] = entry["read"].replace("^(payments-|", "^(payments-|privacy-completions$|", 1)
        self.assertIn("privacy-completions$", entry["read"], "the case, not the gate")
        self.assertIn(
            "payments-svc: read COVERS `privacy-completions`, which it sends to by exchange and so never binds. "
            "The queue shares the name, and read consumes the messages its peers send there",
            run_against(definitions))

    def test_the_write_an_exchange_send_needs_left_out(self):
        definitions = real()
        entry = permission(definitions, "shipping-svc")
        self.assertIn("|privacy-completions$|", entry["write"], "the case, not the gate")
        entry["write"] = entry["write"].replace("|privacy-completions$|", "|")
        self.assertIn(
            "shipping-svc: write does not cover `privacy-completions`, the exchange its own Endpoints addresses. "
            "The send is refused and the message goes nowhere",
            run_against(definitions))

    def test_a_queue_two_services_send_to_by_queue_address_is_refused(self):
        # Every holder sending by `queue:` binds Privacy's queue, so each holds the read that consumes it.
        failures = run_with_sources(real(), 'new("exchange:privacy-completions")', 'new("queue:privacy-completions")')
        self.assertIn(
            f"`privacy-completions`: 6 services send to it ({self.HOLDERS}), and {self.HOLDERS} by "
            "`queue:privacy-completions`, which binds it, so the read that bind takes consumes what the others "
            "send. Send to `exchange:privacy-completions` instead",
            failures)

    def test_one_holder_sending_by_queue_address_beside_five_by_exchange_is_refused(self):
        failures = run_with_sources(
            real(),
            'new("exchange:privacy-completions")',
            'new("queue:privacy-completions")',
            under="/Payments.Infrastructure/")
        self.assertIn(
            f"`privacy-completions`: 6 services send to it ({self.HOLDERS}), and payments-svc by "
            "`queue:privacy-completions`, which binds it, so the read that bind takes consumes what the others "
            "send. Send to `exchange:privacy-completions` instead",
            failures)

    def test_one_service_sending_by_queue_address_is_not_refused(self):
        self.assertFalse(any("services send to it" in f for f in run_against(real())))

    def shipping_sends_to_orderings_queue(self, scheme: str) -> list[str]:
        definitions = real()
        entry = permission(definitions, "shipping-svc")
        for verb in ("configure", "write"):
            self.assertIn("|privacy-completions$|", entry[verb], "the case, not the gate")
            entry[verb] = entry[verb].replace("privacy-completions", "ordering-commands")
        return run_with_sources(
            definitions,
            'new("exchange:privacy-completions")',
            f'new("{scheme}:ordering-commands")',
            under="/Shipping.Infrastructure/")

    def test_a_peer_sending_by_exchange_beside_the_queues_owner_is_not_refused(self):
        # Ordering sends to its own queue by `queue:`, and the read that takes is the one its endpoint runs on.
        sends, consumes = gate.sends_and_consumes(gate.messaging_dirs()["Ordering"])
        self.assertIn("ordering-commands", sends & consumes, "the case, not the gate")
        self.assertEqual([], self.shipping_sends_to_orderings_queue("exchange"))

    def test_a_peer_sending_by_queue_address_beside_the_queues_owner_is_refused(self):
        self.assertIn(
            "`ordering-commands`: 2 services send to it (ordering-svc, shipping-svc), and shipping-svc by "
            "`queue:ordering-commands`, which binds it, so the read that bind takes consumes what the others "
            "send. Send to `exchange:ordering-commands` instead",
            self.shipping_sends_to_orderings_queue("queue"))

    def test_every_address_in_the_source_is_read(self):
        # The subject, counted by a pattern wider than the gate's: an address it cannot read is a sender nobody counts.
        for name, path in gate.messaging_dirs().items():
            for scheme in ("queue", "exchange"):
                written = sum(len(re.findall(rf'"{scheme}:', gate.read(file))) for file in path.rglob("*.cs"))
                self.assertEqual(written, len(gate.addressed(path, scheme)), f"{name}: {scheme}:")
        self.assertIn("ordering-proposal-timers", gate.addressed(gate.messaging_dirs()["Ordering"], "queue"))

    def test_an_interpolated_address_no_constant_answers_is_refused(self):
        failures = run_with_sources(real(), "{DependencyInjection.ProposalTimersQueue}", "{Elsewhere.NoSuchQueue}")
        self.assertEqual(1, len(failures), failures)
        self.assertIn("Ordering.Infrastructure: an address interpolates `NoSuchQueue`", failures[0])


class ConfigureAndReadAreBoundedToo(unittest.TestCase):
    """Each account declares and binds its own context and the ones its Messaging code names, and no others."""

    SERVICES = (
        "catalog-svc",
        "ordering-svc",
        "inventory-svc",
        "payments-svc",
        "shipping-svc",
        "notifications-svc",
        "bff-svc")

    def failures_with(self, user: str, verb: str, change) -> list[str]:
        definitions = real()
        entry = permission(definitions, user)
        before = entry[verb]
        entry[verb] = change(before)
        self.assertNotEqual(before, entry[verb], "the case, not the gate")
        return run_against(definitions)

    def test_every_account_widened_to_everything_is_refused(self):
        for user in self.SERVICES:
            for verb in ("configure", "read"):
                with self.subTest(user=user, verb=verb):
                    failures = self.failures_with(user, verb, lambda _: ".*")
                    self.assertTrue(any(f.startswith(f"{user}: {verb} COVERS") for f in failures), failures)

    def test_a_context_the_service_does_not_consume(self):
        for verb in ("configure", "read"):
            with self.subTest(verb=verb):
                failures = self.failures_with(
                    "shipping-svc",
                    verb,
                    lambda grant: grant.replace("|MassTransit:", r"|Common\.Contracts\.Payments\.V1:|MassTransit:"))
                self.assertTrue(
                    any(f"shipping-svc: {verb} COVERS `Common.Contracts.Payments.V1:" in f for f in failures),
                    failures)

    def test_a_context_the_service_consumes_left_out(self):
        for verb in ("configure", "read"):
            with self.subTest(verb=verb):
                failures = self.failures_with("shipping-svc", verb, lambda grant: grant.replace("Ordering|", ""))
                self.assertTrue(
                    any(f"shipping-svc: {verb} does not cover `Common.Contracts.Ordering.V1:" in f for f in failures),
                    failures)

    def test_its_own_contracts_left_out_of_read(self):
        failures = self.failures_with(
            "catalog-svc",
            "read",
            lambda grant: grant.replace(r"Common\.Contracts\.Catalog\.V1:|", ""))
        self.assertTrue(any("catalog-svc: read does not cover its own contracts" in f for f in failures), failures)

    def test_a_later_version_of_its_own_contracts_left_out(self):
        # ADR-282: the version is in the namespace, so each one is an exchange prefix of its own.
        for verb, cut in (
            ("configure", r"\.(Inventory|Ordering)\.V2:|"),
            ("write", r"\.Ordering\.V2:|"),
            ("read", r"Common\.Contracts\.(Inventory|Ordering)\.V2:|")
        ):
            with self.subTest(verb=verb):
                failures = self.failures_with("ordering-svc", verb, lambda grant: grant.replace(cut, ""))
                self.assertIn(
                    f"ordering-svc: {verb} does not cover its own contracts `Common.Contracts.Ordering.V2:`",
                    failures)

    def test_a_later_version_of_a_peer_s_contracts_written(self):
        failures = self.failures_with(
            "payments-svc",
            "write",
            lambda grant: grant.replace("|MassTransit:", r"|Common\.Contracts\.Ordering\.V2:|MassTransit:"))
        self.assertTrue(
            any("payments-svc: write COVERS `Common.Contracts.Ordering.V2:" in f for f in failures),
            failures)

    def test_a_service_with_no_contracts_still_owns_its_first_version(self):
        self.assertEqual({"Common.Contracts.Notifications.V1:"}, gate.owned_contracts("notifications-svc", set()))
        self.assertEqual(
            {"Common.Contracts.Catalog.V1:", "Common.Contracts.Catalog.V12:"},
            gate.owned_contracts("catalog-svc", {"Common.Contracts.Catalog.V12:", "Common.Contracts.Ordering.V1:"}))

    def test_the_interface_exchange_read(self):
        failures = self.failures_with(
            "catalog-svc",
            "read",
            lambda grant: grant.replace("|MassTransit:", r"|Common\.Contracts:|MassTransit:"))
        self.assertTrue(
            any("catalog-svc: read COVERS `Common.Contracts:IIntegrationEvent`" in f for f in failures),
            failures)

    def test_a_peer_s_private_vocabulary_configured(self):
        failures = self.failures_with(
            "catalog-svc",
            "configure",
            lambda grant: grant.replace("|MassTransit:", r"|Ordering\.Infrastructure\.Messaging:|MassTransit:"))
        self.assertTrue(
            any("catalog-svc: configure COVERS `Ordering.Infrastructure.Messaging:" in f for f in failures),
            failures)

    def test_the_contexts_are_the_ones_the_code_names(self):
        # The subject: code, not a comment, and from the tree's own directories.
        with tempfile.TemporaryDirectory() as directory:
            planted = Path(directory) / "Consumers.cs"
            planted.write_text(
                "using Common.Contracts.Ordering.V1;\n"
                "// Common.Contracts.Payments.V1 is not consumed here.\n"
                "const string S = \"Common.Contracts.Shipping.V1\";\n",
                encoding="utf-8")
            self.assertEqual({"Common.Contracts.Ordering.V1:"}, gate.referenced_contexts(Path(directory), self.names()))
        found = gate.referenced_contexts(gate.messaging_dirs()["Shipping"], self.names())
        self.assertEqual(
            {"Common.Contracts.Ordering.V1:", "Common.Contracts.Ordering.V2:", "Common.Contracts.Privacy.V1:"},
            found)

    @staticmethod
    def names() -> dict[str, set[str]]:
        return gate.declared_names(gate.CONTRACTS.rglob("*.cs"))

    def test_a_context_named_only_by_its_type_is_read(self):
        # A namespace imported by a global using leaves the type alone in the file.
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "Consumers.cs").write_text(
                "x.AddConsumer<IntegrationEventConsumer<PaymentDeclined>>();\n",
                encoding="utf-8")
            self.assertEqual({"Common.Contracts.Payments.V1:"}, gate.referenced_contexts(Path(directory), self.names()))

    def test_a_type_argument_beside_a_nested_generic_is_read(self):
        self.assertEqual(
            {"PaymentDeclined", "List", "int", "TState"},
            gate.type_arguments("Consume<PaymentDeclined, List<int>>(); Saga<TState> s; if (a < b) { }"))

    def test_a_comparison_does_not_pair_with_a_later_generic_s_close(self):
        # Once `Event<Started>` is removed, nothing may join the `<` before it to the `>` after it.
        code = ("bool Late => Attempts < Max;\nEvent<Started> S { get; private set; }\n"
                "enum Reason { Late, PaymentDeclined, Other }\nbool Due => D > 0;\n")
        self.assertEqual({"Started"}, gate.type_arguments(code))

    def test_a_name_outside_a_type_argument_is_not_a_consumer(self):
        # Saga state carrying a flag spelt like an event is not a subscription to that event's context.
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "State.cs").write_text(
                "public bool PaymentDeclined { get; set; }\n"
                "CompositeEvent(() => Ready, x => x.Flags, PaymentDeclined, PaymentRefunded);\n",
                encoding="utf-8")
            self.assertEqual(set(), gate.referenced_contexts(Path(directory), self.names()))

    def test_a_type_two_contexts_declare_reaches_neither(self):
        names = {"Common.Contracts.Ordering.V1:": {"Line"}, "Common.Contracts.Payments.V1:": {"Line"}}
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "Consumers.cs").write_text(
                "x.AddConsumer<IntegrationEventConsumer<Line>>();\n",
                encoding="utf-8")
            self.assertEqual(set(), gate.referenced_contexts(Path(directory), names))

    def test_the_types_consumed_are_the_type_arguments_one_context_declares(self):
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "Consumers.cs").write_text(
                "x.AddConsumer<IntegrationEventConsumer<PaymentDeclined>>();\n"
                "// IntegrationEventConsumer<PaymentRefunded> is not consumed here.\n",
                encoding="utf-8")
            self.assertEqual(
                {("Common.Contracts.Payments.V1:", "PaymentDeclined")},
                gate.consumed_types(Path(directory), self.names(), set()))

    def test_a_type_named_through_an_alias_is_consumed(self):
        names = {"Common.Contracts.Ordering.V2:": {"OrderPlaced"}}
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "Consumers.cs").write_text(
                "x.AddConsumer<IntegrationEventConsumer<V2.OrderPlaced>>();\n",
                encoding="utf-8")
            self.assertEqual(
                {("Common.Contracts.Ordering.V2:", "OrderPlaced")},
                gate.consumed_types(Path(directory), names, set()))

    def test_a_type_two_contexts_declare_is_consumed_in_each_the_service_names(self):
        # Owed rather than dropped: a fault exchange missing from the grant is a fault the broker refuses.
        names = {
            "Common.Contracts.Ordering.V1:": {"Line"},
            "Common.Contracts.Payments.V1:": {"Line"},
            "Common.Contracts.Shipping.V1:": {"Line"}}
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "Consumers.cs").write_text(
                "x.AddConsumer<IntegrationEventConsumer<Line>>();\n",
                encoding="utf-8")
            found = gate.consumed_types(
                Path(directory),
                names,
                {"Common.Contracts.Ordering.V1:", "Common.Contracts.Payments.V1:"})
        self.assertEqual({("Common.Contracts.Ordering.V1:", "Line"), ("Common.Contracts.Payments.V1:", "Line")}, found)

    def test_a_subdirectory_of_messaging_is_read(self):
        with tempfile.TemporaryDirectory() as directory:
            nested = Path(directory) / "Sagas"
            nested.mkdir()
            (nested / "Saga.cs").write_text(
                "using Common.Contracts.Shipping.V1;\n"
                "Uri a = new(\"queue:shipping-commands\");\n"
                "const string ReplyQueue = \"probe-replies\";\n",
                encoding="utf-8")
            self.assertEqual({"Common.Contracts.Shipping.V1:"}, gate.referenced_contexts(Path(directory), self.names()))
            self.assertEqual(({"shipping-commands"}, {"probe-replies"}), gate.sends_and_consumes(Path(directory)))

    def test_a_namespace_in_a_messaging_subdirectory_is_private_too(self):
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "DependencyInjection.cs").write_text(
                "namespace Probe.Infrastructure.Messaging;\n",
                encoding="utf-8")
            nested = Path(directory) / "Sagas"
            nested.mkdir()
            (nested / "Timeouts.cs").write_text(
                "namespace Probe.Infrastructure.Messaging.Sagas;\n"
                "public sealed record Expired;\n",
                encoding="utf-8")
            self.assertEqual(
                {"Probe.Infrastructure.Messaging:", "Probe.Infrastructure.Messaging.Sagas:"},
                gate.private_namespaces(Path(directory)))

    def test_a_pattern_that_finds_no_context_is_refused(self):
        original = gate.referenced_contexts
        gate.referenced_contexts = lambda directory, names: set()
        try:
            failures = run_against(real())
        finally:
            gate.referenced_contexts = original
        self.assertTrue(any("names a Common.Contracts context" in f for f in failures), failures)


class TheFaultExchangesAreReadOnlyAsSources(unittest.TestCase):
    """Read on the framework prefix reaches the sources a fault's publish binds from, and not the root."""

    FRAMEWORK = "MassTransit:("

    def failures_with(self, read_tail: str, user: str = "catalog-svc") -> list[str]:
        definitions = real()
        entry = permission(definitions, user)
        self.assertEqual(1, entry["read"].count(self.FRAMEWORK), "the case, not the gate")
        entry["read"] = entry["read"][: entry["read"].index(self.FRAMEWORK)] + read_tail
        return run_against(definitions)

    def with_catalog_faults(self, alternative: str) -> list[str]:
        """Catalog's real fault read with one more namespace alternative."""
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        self.assertTrue(entry["read"].endswith(")))"), "the case, not the gate")
        entry["read"] = entry["read"][:-3] + f"|{alternative})))"
        return run_against(definitions)

    def test_the_fault_read_before_the_narrowing_is_refused(self):
        # One alternative covering every namespace's fault exchange.
        failures = self.failures_with("MassTransit:(ReceiveFault$|Fault--))")
        self.assertIn(
            "catalog-svc: read COVERS `MassTransit:Fault--Common.Contracts.Payments.V1:Anything--`, a fault "
            "exchange in `Common.Contracts.Payments.V1:` of a type it does not consume. A queue of its own bound "
            "there receives each faulted message whole",
            failures)

    def test_a_consumed_namespace_read_whole_is_refused(self):
        # ADR-192's narrowing: Catalog consumes one Inventory type, and the namespace holds others' messages.
        failures = self.with_catalog_faults(r"Common\.Contracts\.Inventory\.V2:")
        self.assertTrue(
            any("catalog-svc: read COVERS `MassTransit:Fault--Common.Contracts.Inventory.V2:Anything--`" in f
                for f in failures),
            failures)

    def test_a_holder_reading_privacys_completions_fault_is_refused(self):
        # Shipping consumes Privacy's requests, and the completions consumer's fault carries other holders' answers.
        definitions = real()
        entry = permission(definitions, "shipping-svc")
        self.assertEqual(1, entry["read"].count("--$|"), "the case, not the gate")
        completions = r"Common\.Contracts\.Privacy\.V1:PersonalDataDeleteCompleted--$|"
        entry["read"] = entry["read"].replace("--$|", f"--$|{completions}")
        failures = run_against(definitions)
        self.assertIn(
            "shipping-svc: read COVERS `MassTransit:Fault--Common.Contracts.Privacy.V1:PersonalDataDeleteCompleted--`, "
            "a fault exchange in `Common.Contracts.Privacy.V1:` of a type it does not consume. A queue of its own "
            "bound there receives each faulted message whole",
            failures)

    def test_a_consumed_type_s_fault_left_out(self):
        definitions = real()
        entry = permission(definitions, "catalog-svc")
        cut = r"Common\.Contracts\.Inventory\.V2:StockLevelChanged--$|"
        self.assertEqual(1, entry["read"].count(cut), "the case, not the gate")
        entry["read"] = entry["read"].replace(cut, "")
        self.assertIn(
            "catalog-svc: read does not cover `MassTransit:Fault--Common.Contracts.Inventory.V2:"
            "StockLevelChanged--`, the source of the binding a fault's publish declares, so the fault is "
            "refused (§13.6)",
            run_against(definitions))

    def test_the_root_contract_namespace_s_fault_exchange_is_refused(self):
        # No context's dotted prefix, so only the root's own probe reaches it.
        failures = self.with_catalog_faults(r"Common\.Contracts:")
        self.assertIn(
            "catalog-svc: read COVERS `MassTransit:Fault--Common.Contracts:Anything--`, a fault exchange "
            "in `Common.Contracts:` of a type it does not consume. A queue of its own bound there receives "
            "each faulted message whole",
            failures)

    def test_a_peer_context_s_fault_exchange_is_refused(self):
        failures = self.with_catalog_faults(r"Common\.Contracts\.Privacy\.V1:")
        self.assertTrue(
            any("catalog-svc: read COVERS `MassTransit:Fault--Common.Contracts.Privacy.V1:" in f
                for f in failures),
            failures)

    def test_a_peer_s_private_fault_exchange_is_refused(self):
        failures = self.with_catalog_faults(r"Ordering\.Infrastructure\.Messaging:")
        self.assertTrue(
            any("a fault exchange in `Ordering.Infrastructure.Messaging:`" in f for f in failures),
            failures)

    def test_one_real_fault_exchange_named_exactly_is_refused(self):
        # An invented type name cannot match a grant naming one real message, so the declared ones are probed.
        declared = sorted(gate.declared_names(gate.CONTRACTS.rglob("*.cs"))["Common.Contracts.Payments.V1:"])
        self.assertTrue(declared, "the case, not the gate")
        failures = self.with_catalog_faults(rf"Common\.Contracts\.Payments\.V1:{declared[0]}--")
        self.assertTrue(
            any(f"catalog-svc: read COVERS `MassTransit:Fault--Common.Contracts.Payments.V1:{declared[0]}--`" in f
                for f in failures),
            failures)

    def test_a_fault_exchange_in_no_known_namespace_is_refused(self):
        failures = self.with_catalog_faults("Elsewhere:")
        self.assertIn(
            "catalog-svc: read COVERS `MassTransit:Fault--Elsewhere:Anything--`, a fault exchange in "
            "no namespace it consumes",
            failures)

    def test_the_whole_prefix_is_refused(self):
        failures = self.failures_with("MassTransit:)")
        self.assertTrue(
            any("catalog-svc: read COVERS `MassTransit:Fault`, which no fault" in f for f in failures),
            failures)
        self.assertTrue(any("catalog-svc: read COVERS `MassTransit:Anything`" in f for f in failures), failures)

    def test_the_root_alone_is_refused(self):
        failures = self.failures_with("MassTransit:(ReceiveFault$|Fault))")
        self.assertTrue(any("catalog-svc: read COVERS `MassTransit:Fault`" in f for f in failures), failures)

    def test_the_receive_fault_left_out(self):
        failures = self.failures_with("MassTransit:Fault--)")
        self.assertTrue(
            any("catalog-svc: read does not cover `MassTransit:ReceiveFault`" in f for f in failures),
            failures)

    def test_a_typed_fault_left_out(self):
        failures = self.failures_with("MassTransit:ReceiveFault$)")
        self.assertTrue(any("catalog-svc: read does not cover `MassTransit:Fault--" in f for f in failures), failures)

    def test_a_private_timeout_s_fault_left_out(self):
        # The saga consumes its own timeouts, so their faults bind from a namespace outside Common.Contracts.
        failures = self.failures_with(r"MassTransit:(ReceiveFault$|Fault--Common\.))", "ordering-svc")
        self.assertTrue(
            any("ordering-svc: read does not cover `MassTransit:Fault--Ordering.Infrastructure.Messaging:" in f
                for f in failures),
            failures)


class TheFileHoldsOnlyWhatIsJudged(unittest.TestCase):
    """What the broker imports at boot and the gate keys or reads."""

    TOPOLOGY = {
        "bindings": {
            "source": "catalog-relay",
            "vhost": "/",
            "destination": "ordering-commands",
            "destination_type": "queue",
            "routing_key": "",
            "arguments": {}},
        "exchanges": {
            "name": "catalog-relay",
            "vhost": "/",
            "type": "fanout",
            "durable": True,
            "auto_delete": False,
            "internal": False,
            "arguments": {}},
        "queues": {"name": "catalog-extra", "vhost": "/", "durable": True, "auto_delete": False, "arguments": {}},
        "policies": {
            "vhost": "/",
            "name": "relay",
            "pattern": "^catalog-",
            "apply-to": "queues",
            "definition": {"dead-letter-exchange": "", "dead-letter-routing-key": "ordering-commands"},
            "priority": 0},
        "parameters": {
            "vhost": "/",
            "component": "shovel",
            "name": "relay",
            "value": {"src-queue": "catalog-commands", "dest-queue": "ordering-commands"}},
        "global_parameters": {"name": "cluster_name", "value": "elsewhere"},
        "topic_permissions": {"user": "catalog-svc", "vhost": "/", "exchange": "", "write": ".*", "read": ".*"},
    }

    def test_each_topology_key_is_refused_when_not_empty(self):
        for key, item in self.TOPOLOGY.items():
            with self.subTest(key=key):
                definitions = real()
                self.assertEqual([], definitions[key], "the case, not the gate")
                definitions[key] = [item]
                failures = run_against(definitions)
                self.assertTrue(any(f"`{key}` is not empty" in f for f in failures), failures)

    def test_a_key_the_gate_has_never_seen_is_refused(self):
        definitions = real()
        definitions["shovels"] = [{"name": "relay"}]
        failures = run_against(definitions)
        self.assertTrue(any("`shovels` is not empty" in f for f in failures), failures)

    def test_a_broad_grant_on_the_root_hidden_behind_a_second_vhost(self):
        definitions = real()
        definitions["vhosts"].append({"name": "shadow"})
        broad = permission(definitions, "catalog-svc")
        broad["write"] = ".*"
        compliant = copy.deepcopy(permission(real(), "catalog-svc"))
        compliant["vhost"] = "shadow"
        definitions["permissions"].append(compliant)

        failures = run_against(definitions)
        self.assertTrue(any("not exactly `/`" in f for f in failures), failures)
        self.assertTrue(any("catalog-svc: holds a grant on vhost `shadow`" in f for f in failures), failures)

    def test_a_second_entry_on_the_root_is_refused(self):
        definitions = real()
        broad = copy.deepcopy(permission(definitions, "catalog-svc"))
        broad["write"] = ".*"
        definitions["permissions"].insert(0, broad)
        failures = run_against(definitions)
        self.assertTrue(any("catalog-svc: holds two permission entries" in f for f in failures), failures)

    def test_a_user_declared_twice_is_refused(self):
        definitions = real()
        user = copy.deepcopy(next(u for u in definitions["users"] if u["name"] == "catalog-svc"))
        user["tags"] = ["administrator"]
        definitions["users"].insert(0, user)
        failures = run_against(definitions)
        self.assertTrue(any("catalog-svc: is declared twice" in f for f in failures), failures)


class TheAccountsThemselves(unittest.TestCase):
    def test_guest_is_refused(self):
        definitions = real()
        definitions["users"].append({
            "name": "guest",
            "password_hash": "irrelevant",
            "hashing_algorithm": "rabbit_password_hashing_sha256",
            "tags": [],
        })

        failures = run_against(definitions)
        self.assertTrue(
            any("guest" in f for f in failures),
            f"the gate accepted the shared principal #44 is about: {failures}")

    def test_a_service_account_carrying_a_tag_is_refused(self):
        definitions = real()
        for user in definitions["users"]:
            if user["name"] == "catalog-svc":
                user["tags"] = ["administrator"]

        failures = run_against(definitions)
        self.assertTrue(
            any("administrator" in f or "tags" in f for f in failures),
            f"the gate accepted an administrator service account: {failures}")

    def test_a_service_with_source_and_no_account_is_refused(self):
        # The scaffold gap: a rendered service that cannot authenticate at all.
        definitions = real()
        definitions["users"] = [u for u in definitions["users"] if u["name"] != "catalog-svc"]
        definitions["permissions"] = [
            e for e in definitions["permissions"] if e["user"] != "catalog-svc"]

        failures = run_against(definitions)
        self.assertTrue(
            any("Catalog" in f for f in failures),
            f"the gate accepted a service with no broker account: {failures}")

    def test_an_account_for_a_service_that_does_not_exist_is_refused(self):
        definitions = real()
        template = copy.deepcopy(permission(definitions, "catalog-svc"))
        template["user"] = "phantom-svc"
        definitions["permissions"].append(template)
        definitions["users"].append({
            "name": "phantom-svc",
            "password_hash": "irrelevant",
            "hashing_algorithm": "rabbit_password_hashing_sha256",
            "tags": [],
        })

        failures = run_against(definitions)
        self.assertTrue(
            any("phantom-svc" in f for f in failures),
            f"the gate accepted a live credential for no service: {failures}")


class AServiceThatPublishesNothing(unittest.TestCase):
    """The selector check 3 reads, over trees of its own and over the repository's."""

    def run_over_tree(self, domain: bool) -> bool:
        with tempfile.TemporaryDirectory() as directory:
            services = Path(directory)
            (services / "Probe" / "Probe.Infrastructure" / "Messaging").mkdir(parents=True)
            if domain:
                (services / "Probe" / "Probe.Domain").mkdir(parents=True)
                (services / "Probe" / "Probe.Domain" / "Probe.Domain.csproj").write_text("<Project />")
            original = gate.SERVICES
            gate.SERVICES = services
            try:
                return gate.publishes("Probe")
            finally:
                gate.SERVICES = original

    def test_a_service_with_a_domain_project_publishes(self):
        self.assertTrue(self.run_over_tree(domain=True))

    def test_a_service_with_no_domain_project_publishes_nothing(self):
        self.assertFalse(self.run_over_tree(domain=False))

    def test_the_selector_finds_a_publisher_in_the_repository(self):
        # The floor: a glob that matched nothing would call every service a pure consumer.
        self.assertTrue(any(gate.publishes(name) for name in gate.messaging_dirs()))

    def test_a_service_that_publishes_nothing_is_refused_a_contract_write(self):
        definitions = real()
        consumers = [name for name in gate.messaging_dirs() if not gate.publishes(name)]
        self.assertTrue(consumers, "no service in the tree publishes nothing: the selector, or the tree")
        entry = permission(definitions, f"{consumers[0].lower()}-svc")
        entry["write"] = entry["write"].replace("|MassTransit:", "|Common\\.Contracts|MassTransit:")

        failures = run_against(definitions)
        self.assertTrue(
            any("no Domain project to publish from" in f for f in failures),
            f"the gate accepted a contract write for a service that publishes nothing: {failures}")


class AHostsMessagingIsReadToo(unittest.TestCase):
    """The second glob in `messaging_dirs`, over a host tree of its own (ADR-051)."""

    def found_over(self, layout: str) -> dict:
        with tempfile.TemporaryDirectory() as directory:
            hosts = Path(directory) / "Edge"
            (hosts / layout).mkdir(parents=True)
            original = gate.HOSTS
            gate.HOSTS = hosts
            try:
                return gate.messaging_dirs()
            finally:
                gate.HOSTS = original

    def test_a_host_s_messaging_directory_is_keyed_by_its_tree(self):
        # Keyed as a service's is, by the directory above the project, so the BFF's account is bff-svc.
        self.assertIn("Edge", self.found_over("Edge.Api/Messaging"))

    def test_a_messaging_directory_deeper_in_a_host_is_not_read(self):
        # A host has no Infrastructure project (§10.1), so only its own project's root is the selector.
        # The whole result, against a host holding none: a widened glob keys the deeper one Edge.Api.
        self.assertEqual(self.found_over("Edge.Api"), self.found_over("Edge.Api/Orders/Messaging"))

    def test_two_messaging_directories_keying_to_one_account_are_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            hosts = Path(directory) / "Edge"
            (hosts / "Edge.Api" / "Messaging").mkdir(parents=True)
            (hosts / "Edge.Admin" / "Messaging").mkdir(parents=True)
            original, original_failures = gate.HOSTS, gate.failures
            gate.HOSTS, gate.failures = hosts, []
            try:
                found = gate.messaging_dirs()
                refused = list(gate.failures)
            finally:
                gate.HOSTS, gate.failures = original, original_failures

        self.assertIn("Edge", found)
        self.assertEqual(1, len(refused), refused)
        self.assertIn("Edge: two Messaging directories key to one account", refused[0])
        self.assertIn("Edge.Admin/Messaging", refused[0])
        self.assertIn("Edge.Api/Messaging", refused[0])

    def test_the_services_are_still_read_beside_a_host(self):
        self.assertIn("Catalog", self.found_over("Edge.Api/Messaging"))

    def test_the_hosts_tree_is_one_of_the_inputs_the_workflow_watches(self):
        self.assertIn("src/BFF", gate.SOURCE_INPUTS)

    def test_the_repository_s_bff_is_read(self):
        # The floor over the real tree: a glob that matched nothing would leave bff-svc an orphan account.
        self.assertIn("BFF", gate.messaging_dirs())

    def test_a_host_publishes_nothing(self):
        self.assertFalse(gate.publishes("BFF"))

    def test_the_bff_account_is_refused_a_contract_write(self):
        definitions = real()
        entry = permission(definitions, "bff-svc")
        entry["write"] = entry["write"].replace("|MassTransit:", "|Common\\.Contracts|MassTransit:")

        failures = run_against(definitions)
        self.assertTrue(
            any("bff-svc" in f and "no Domain project to publish from" in f for f in failures),
            f"the gate accepted a contract write for a host that publishes nothing: {failures}")

    def test_a_host_with_messaging_and_no_account_is_refused(self):
        definitions = real()
        definitions["users"] = [u for u in definitions["users"] if u["name"] != "bff-svc"]
        definitions["permissions"] = [e for e in definitions["permissions"] if e["user"] != "bff-svc"]

        failures = run_against(definitions)
        self.assertTrue(
            any(f.startswith("BFF:") for f in failures),
            f"the gate accepted a consuming host with no broker account: {failures}")


class CheckThreeFollowsTheSelector(unittest.TestCase):
    """What the account owes and may hold, once `publishes` has answered for a service."""

    INTERFACE = "Common.Contracts:IIntegrationEvent"
    UNPUBLISHED_WRITE = "^(catalog-|MassTransit:)"
    UNPUBLISHED_CONFIGURE = r"^(catalog-|Common\.Contracts\.Inventory\.V2:|MassTransit:)"

    def run_with_catalog(self, publishes: bool, write: str | None = None, configure: str | None = None) -> list[str]:
        definitions = real()
        if write is not None:
            permission(definitions, "catalog-svc")["write"] = write
        if configure is not None:
            permission(definitions, "catalog-svc")["configure"] = configure
        original_publishes, original_prefixes = gate.publishes, gate.contract_prefixes
        gate.publishes = lambda service: publishes if service == "Catalog" else original_publishes(service)
        # A service with no Domain project has no contracts namespace either (§4.1).
        gate.contract_prefixes = lambda: {p for p in original_prefixes() if ".Catalog." not in p or publishes}
        try:
            return [f for f in run_against(definitions) if "catalog-svc" in f]
        finally:
            gate.publishes, gate.contract_prefixes = original_publishes, original_prefixes

    def test_a_service_that_publishes_nothing_is_refused_a_contract_write(self):
        failures = self.run_with_catalog(publishes=False)
        self.assertTrue(any("write COVERS" in f and self.INTERFACE in f for f in failures), failures)

    def test_a_service_that_publishes_nothing_is_not_owed_the_interface_exchange(self):
        self.assertEqual(
            [],
            self.run_with_catalog(publishes=False, write=self.UNPUBLISHED_WRITE, configure=self.UNPUBLISHED_CONFIGURE))

    def test_a_service_that_publishes_nothing_is_refused_the_interface_exchange_s_configure(self):
        failures = self.run_with_catalog(publishes=False, write=self.UNPUBLISHED_WRITE)
        self.assertTrue(
            any(f"configure COVERS `{self.INTERFACE}`, which only a publisher declares" in f for f in failures),
            failures)

    def test_a_service_that_publishes_nothing_is_refused_one_named_contract(self):
        failures = self.run_with_catalog(
            publishes=False,
            write=r"^(catalog-|Common\.Contracts\.Catalog\.V1:PriceChanged|MassTransit:)")
        self.assertTrue(any("write COVERS `Common.Contracts.Catalog.V1:PriceChanged`" in f for f in failures), failures)

    def test_a_publisher_still_owes_the_interface_exchange(self):
        failures = self.run_with_catalog(publishes=True, write=self.UNPUBLISHED_WRITE)
        self.assertTrue(any("write does not cover" in f and self.INTERFACE in f for f in failures), failures)


class AScaffoldedServiceIsNotRefused(unittest.TestCase):
    def test_an_account_whose_context_has_no_contracts_yet_is_allowed(self):
        # §4.5's scaffold grants its own context before `Common.Contracts` holds
        # one (test_new_service pins the grant), and the dogfood found the gate
        # refusing exactly that. Catalog keeps its source, so check 4 is reached,
        # and its whole grant, the Inventory binding its code still needs
        # included: only the namespace goes.
        definitions = real()
        original_prefixes = gate.contract_prefixes
        gate.contract_prefixes = lambda: {p for p in original_prefixes() if ".Catalog." not in p}
        try:
            failures = [f for f in run_against(definitions) if "catalog-svc" in f]
        finally:
            gate.contract_prefixes = original_prefixes

        self.assertEqual([], failures, "the gate refused a correctly scaffolded service")


class TheFixtureCheckLooksAtEveryFixture(unittest.TestCase):
    """Check 6's subject: what it is looking at, not what it found.

    A case over the result cannot see a reach that has narrowed to whatever a
    constant happens to name, so the search is asserted against the tree on
    its own, apart from any mapping. The expectation is spelled by a plain
    substring over every `.cs` file under `tests/`, which shares neither the
    pattern nor the scanner with the code it judges: two spellings of one
    convention would agree with each other while both missed a fixture.
    """

    def test_the_search_reaches_every_file_that_starts_a_broker(self):
        expected = {
            path for path in gate.TESTS.rglob("*.cs")
            if "RabbitMqBuilder" in path.read_text(encoding="utf-8")
        }
        self.assertTrue(expected, "no broker fixture on disk: the case, not the gate")
        self.assertEqual(expected, set(gate.broker_fixtures()))

    def test_a_fixture_under_another_name_is_still_found(self):
        # The narrowing a filename constant cannot report: a broker fixture
        # that is neither `*.TestSupport` nor `ServiceFixture.cs`. Planted in
        # a temporary tree, because a case that writes into the checkout it is
        # judging leaves the next check reading its leftovers.
        original_tests = gate.TESTS
        with tempfile.TemporaryDirectory() as tmp:
            planted = Path(tmp) / "Platform.IntegrationTests" / "BrokerHarness.cs"
            planted.parent.mkdir(parents=True)
            planted.write_text(mapping_text(), encoding="utf-8")
            gate.TESTS = Path(tmp)
            try:
                self.assertEqual([planted], gate.broker_fixtures())
            finally:
                gate.TESTS = original_tests

    def test_the_real_fixtures_pass(self):
        # The positive control the mutations below are evidence against.
        original_failures = gate.failures
        gate.failures = []
        try:
            gate.check_fixture_matches_dockerfile()
            self.assertEqual([], gate.failures)
        finally:
            gate.failures = original_failures

    def test_a_drift_outside_the_first_fixture_is_refused(self):
        # A mapping moved in a fixture other than the first: the case a
        # check reading one named fixture cannot report.
        drifted = mapping_text().replace('"/etc/rabbitmq/conf.d/"', '"/etc/rabbitmq/"')
        failures = run_over_fixtures({
            PLANTED: mapping_text(),
            "Platform.IntegrationTests": drifted,
        })

        self.assertTrue(
            any("Platform.IntegrationTests" in f for f in failures),
            f"a moved mapping outside the named fixture went unreported: {failures}")

    def refuses(self, fixture: str, saying: str, because: str) -> None:
        """One unmapped fixture, and the branch the failure has to come from.

        The fixture's name alone does not say which branch fired — several
        carry it — so every case here names the sentence it expects.
        """
        failures = run_over_fixtures({PLANTED: fixture})
        self.assertTrue(
            any(saying in f for f in failures),
            f"{because}: {failures}")

    def unmapped(self, prefix: str = "") -> str:
        """The stock route with its mappings gone, under an optional header."""
        return prefix + stock_half().replace("WithResourceMapping", "WithNothing")

    def test_a_fixture_that_neither_maps_nor_builds_is_refused(self):
        # Its broker starts with none of the definitions, which is the silent
        # green this check exists for.
        self.refuses(self.unmapped(), "builds no image from its context", "a fixture configuring nothing was accepted")

    def test_a_fixture_naming_the_builder_in_prose_only_is_refused(self):
        # A comment is not a call, whatever the prose says.
        self.refuses(
            self.unmapped("// " + CHAIN + "\n"),
            "builds no image from its context",
            "a commented-out builder excused a fixture that maps nothing")

    def test_a_fixture_naming_the_builder_in_a_literal_only_is_refused(self):
        # A string is not a call either. The mapping regex reads the paths out
        # of the literals, so only the builder search masks them.
        self.refuses(
            self.unmapped('const string B = "' + CHAIN + '";\n'),
            "builds no image from its context",
            "a literal naming the builder excused a fixture that maps nothing")

    def test_a_fixture_naming_the_builder_type_without_building_is_refused(self):
        # The shape the two cases above cannot tell apart from a call: the type
        # in live code, constructing nothing.
        self.refuses(
            self.unmapped("System.Type t = typeof(ImageFromDockerfileBuilder);\n"),
            "builds no image from its context",
            "naming the type excused a fixture that maps nothing")

    def test_a_fixture_building_some_other_image_is_refused(self):
        # A builder is not the broker's builder. This one runs a stock broker
        # with none of the definitions while building a service's image.
        self.refuses(
            self.unmapped("IFutureDockerImage app = new ImageFromDockerfileBuilder()\n"
                          "    .WithDockerfileDirectory(AppContextPath()).Build();\n"),
            "builds no image from its context",
            "a builder for another image excused a fixture that maps nothing")

    def test_a_char_literal_does_not_open_a_string(self):
        # A lone quote inside a char literal opened one that ran to the next
        # quote in the file, which inverted which half of it counted as code.
        self.refuses(
            self.unmapped('private static string U(string v) => v.Trim(\'"\');\n'
                          'const string B = "' + CHAIN + '";\n'),
            "builds no image from its context",
            "a char literal let a string stand in for a call")

    def test_a_raw_literal_is_masked_whole(self):
        # A raw literal's body was masked only while its own quotes were even.
        self.refuses(
            self.unmapped('const string N = """\n'
                          '    Ordering builds with "ImageFromDockerfileBuilder.\n'
                          '    Not us: ' + CHAIN + ' is its route.\n'
                          '    """;\n'),
            "builds no image from its context",
            "a raw literal leaked its body into the code")

    def test_a_commented_out_mapping_is_not_a_mapping(self):
        # The other half of the same scan: a mapping behind `//` is not one,
        # and reading it as one is a broker configured by nothing.
        commented = stock_half().replace(".WithResourceMapping", "// .WithResourceMapping")
        self.refuses(commented, "builds no image from its context", "a commented-out mapping was counted as a real one")

    def test_a_fixture_that_stops_mapping_one_file_is_refused(self):
        # The drift the wrong-directory case cannot show: a file the image
        # carries and the test broker does not.
        dropped = mapping_text().replace('"20-commerce.conf"', '"nothing.conf"')
        self.refuses(dropped, "does not map it", "a file the fixture stopped mapping went unreported")

    def test_a_fixture_mapping_a_file_the_image_lacks_is_refused(self):
        # The mirror, from the same mutation: a file the test broker carries
        # and the image does not.
        dropped = mapping_text().replace('"20-commerce.conf"', '"nothing.conf"')
        self.refuses(dropped, "the Dockerfile does not COPY it", "a mapping of a file the image lacks went unreported")

    def test_a_copy_that_renames_the_file_is_refused(self):
        # The image would hold `renamed.conf` and the test broker
        # `20-commerce.conf`. RabbitMQ loads the definitions by the path the
        # configuration names, so a renamed copy boots with none of them —
        # the directory alone cannot show it, because the directory agrees.
        renaming = gate.read(gate.DOCKERFILE).replace(
            "COPY 20-commerce.conf /etc/rabbitmq/conf.d/20-commerce.conf",
            "COPY 20-commerce.conf /etc/rabbitmq/conf.d/renamed.conf")
        failures = run_over_fixtures({PLANTED: mapping_text()}, renaming)

        self.assertTrue(
            any("renamed.conf" in f for f in failures),
            f"a COPY that renames the file reported a pass: {failures}")

    def test_a_copy_the_pattern_cannot_read_is_refused(self):
        # The Dockerfile side of the same failure the fixtures had: a third
        # COPY nothing parses is a file no fixture is ever asked to map.
        unparsed = gate.read(gate.DOCKERFILE).replace(
            "COPY definitions.json /etc/rabbitmq/definitions.json",
            "COPY definitions.json /etc/rabbitmq/definitions.json\n"
            "COPY --chmod=644 30-extra.conf /etc/rabbitmq/conf.d/30-extra.conf")
        failures = run_over_fixtures({PLANTED: mapping_text()}, unparsed)

        self.assertTrue(
            any("the pattern, not the file" in f for f in failures),
            f"a COPY line the pattern cannot read went unreported: {failures}")

    def test_a_fixture_that_builds_still_maps_its_stock_route(self):
        # Both routes in one file: the image it builds for a scheduling service
        # must not excuse the stock one, even while another fixture maps.
        both = "IFutureDockerImage image = " + CHAIN + ".Build();\n" + self.unmapped()
        failures = run_over_fixtures({PLANTED: both, "Platform.IntegrationTests": mapping_text()})

        self.assertTrue(
            any(PLANTED in f and "starts the stock broker image" in f for f in failures),
            f"a builder excused an unmapped stock route: {failures}")

    def test_a_stock_route_spelt_as_a_literal_tag_is_still_the_stock_route(self):
        # The tree reads the tag through ComposeImage.BaseOf; a fixture that
        # writes it out is the same route and owes the same mapping.
        literal = self.unmapped().replace('ComposeImage.BaseOf("rabbitmq")', '"rabbitmq:4.1-management-alpine"')
        self.assertNotIn("ComposeImage.BaseOf", literal, "the case, not the gate")
        both = "IFutureDockerImage image = " + CHAIN + ".Build();\n" + literal
        failures = run_over_fixtures({PLANTED: both, "Platform.IntegrationTests": mapping_text()})

        self.assertTrue(
            any(PLANTED in f and "starts the stock broker image" in f for f in failures),
            f"a literal stock tag was not read as the stock route: {failures}")

    def test_a_search_matching_nothing_is_refused(self):
        failures = run_over_fixtures({})

        self.assertTrue(
            any("the search, not the tree" in f for f in failures),
            f"an empty fixture set reported a pass: {failures}")


STOCK_CALL = 'ComposeImage.BaseOf("rabbitmq")'


def spelt_4_17(text: str) -> str:
    """A fixture in Testcontainers 4.17's spelling: the image in the constructor, paths typed."""
    text = re.sub(r'\s*\.WithImage\(' + re.escape(STOCK_CALL) + r'\)', "", text)
    text = text.replace("new RabbitMqBuilder()", f"new RabbitMqBuilder({STOCK_CALL})")
    return re.sub(
        r'new FileInfo\((Path\.Combine\(BrokerContextPath\(\), "[^"]+"\))\),(\s*)("[^"]+")',
        r"FilePath.Of(\1),\2DirectoryPath.Of(\3)",
        text)


def spelt_4_6(text: str) -> str:
    """The same fixture in the spelling before it: WithImage, FileInfo and a string."""
    text = text.replace(f"new RabbitMqBuilder({STOCK_CALL})", f"new RabbitMqBuilder().WithImage({STOCK_CALL})")
    return re.sub(
        r'FilePath\.Of\((Path\.Combine\(BrokerContextPath\(\), "[^"]+"\))\),(\s*)DirectoryPath\.Of\(("[^"]+")\)',
        r"new FileInfo(\1),\2\3",
        text)


class BothTestcontainersSpellingsAreRead(unittest.TestCase):
    """Check 6 over the real fixture rewritten into both spellings.

    Testcontainers 4.17 put the image in the constructor and the mapping on
    FilePath and DirectoryPath; a gate reading one spelling misses the other.
    """

    def spellings(self):
        new, old = spelt_4_17(mapping_text()), spelt_4_6(mapping_text())
        self.assertIn("DirectoryPath.Of(", new, "the rewrite, not the gate")
        self.assertIn(f"new RabbitMqBuilder({STOCK_CALL})", new, "the rewrite, not the gate")
        self.assertNotIn(f".WithImage({STOCK_CALL})", new, "the rewrite, not the gate")
        self.assertNotIn("new FileInfo(", new, "the rewrite, not the gate")
        self.assertIn("new FileInfo(", old, "the rewrite, not the gate")
        self.assertNotIn("DirectoryPath.Of(", old, "the rewrite, not the gate")
        self.assertIn(f".WithImage({STOCK_CALL})", old, "the rewrite, not the gate")
        return {"4.17": new, "4.6": old}

    def test_a_fixture_in_either_spelling_passes(self):
        for version, fixture in self.spellings().items():
            with self.subTest(version):
                self.assertEqual([], run_over_fixtures({PLANTED: fixture}))

    def test_a_dropped_file_is_refused_in_either_spelling(self):
        for version, fixture in self.spellings().items():
            with self.subTest(version):
                failures = run_over_fixtures({PLANTED: fixture.replace('"20-commerce.conf"', '"nothing.conf"')})
                self.assertTrue(any("does not map it" in f for f in failures), failures)

    def test_an_unmapped_stock_route_is_refused_in_either_spelling(self):
        # The stock route found by its constructor as well as by WithImage:
        # a builder elsewhere in the file must not excuse it in either.
        for version, fixture in self.spellings().items():
            with self.subTest(version):
                both = ("IFutureDockerImage image = " + CHAIN + ".Build();\n"
                        + fixture.replace("WithResourceMapping", "WithNothing"))
                failures = run_over_fixtures({PLANTED: both, "Platform.IntegrationTests": mapping_text()})
                self.assertTrue(any(PLANTED in f and "starts the stock broker image" in f for f in failures), failures)

    def test_a_stock_image_passed_through_a_helper_is_still_the_stock_route(self):
        # 4.17 takes the image in the constructor, so a fixture sharing one
        # account across both routes hands it on through a helper.
        helped = spelt_4_17(mapping_text()).replace(f"new RabbitMqBuilder({STOCK_CALL})", f"Broker({STOCK_CALL})")
        self.assertNotIn(f"new RabbitMqBuilder({STOCK_CALL})", helped, "the case, not the gate")
        both = ("RabbitMqBuilder Broker(string image) => new RabbitMqBuilder(image);\n"
                "IFutureDockerImage image = " + CHAIN + ".Build();\n"
                + helped.replace("WithResourceMapping", "WithNothing"))
        failures = run_over_fixtures({PLANTED: both, "Platform.IntegrationTests": mapping_text()})
        self.assertTrue(any(PLANTED in f and "starts the stock broker image" in f for f in failures), failures)


class TheDeadLetterOperator(unittest.TestCase):
    """The one account that is not a service's, held to tools/dead-letters/README.md's grant."""

    def operator_failures(self, change) -> list[str]:
        definitions = real()
        change(definitions)
        return [f for f in run_against(definitions) if gate.OPERATOR in f]

    def widen(self, verb: str, extra: str):
        def change(definitions):
            entry = permission(definitions, gate.OPERATOR)
            entry[verb] = f"{entry[verb]}|{extra}" if entry[verb] else extra
        return change

    def test_the_repository_declares_the_operator_these_cases_mutate(self):
        users = {u["name"]: u for u in real()["users"]}
        self.assertEqual(gate.OPERATOR_TAGS, users[gate.OPERATOR]["tags"])

    def test_an_empty_pattern_grants_nothing(self):
        # RabbitMQ's meaning, which an unanchored re.search of "" inverts.
        self.assertFalse(gate.matches("", "ordering-commands"))

    def test_the_account_missing_is_refused(self):
        def change(definitions):
            definitions["users"] = [u for u in definitions["users"] if u["name"] != gate.OPERATOR]
            definitions["permissions"] = [e for e in definitions["permissions"] if e["user"] != gate.OPERATOR]
        failures = self.operator_failures(change)
        self.assertTrue(any("declares no dead-letter-operator" in f for f in failures), failures)

    def test_a_tag_beyond_management_is_refused(self):
        def change(definitions):
            next(u for u in definitions["users"] if u["name"] == gate.OPERATOR)["tags"] = [
                "management",
                "administrator"]
        failures = self.operator_failures(change)
        self.assertTrue(any("carries tags" in f for f in failures), failures)

    def test_a_shipped_password_is_refused(self):
        def change(definitions):
            next(u for u in definitions["users"] if u["name"] == gate.OPERATOR)["password_hash"] = "irrelevant"
        failures = self.operator_failures(change)
        self.assertTrue(any("carries a password hash" in f for f in failures), failures)

    def test_a_read_on_a_live_endpoint_is_refused(self):
        failures = self.operator_failures(self.widen("read", "^ordering-commands$"))
        self.assertTrue(any("read COVERS `ordering-commands`, a live queue" in f for f in failures), failures)

    def test_a_write_on_a_context_s_contracts_is_refused(self):
        failures = self.operator_failures(self.widen("write", "^Common\\.Contracts\\.Ordering"))
        self.assertTrue(any("write COVERS `Common.Contracts.Ordering.V1:Anything`" in f for f in failures), failures)

    def test_a_write_on_the_default_exchange_is_refused(self):
        failures = self.operator_failures(self.widen("write", "^amq\\."))
        self.assertTrue(any("write COVERS `amq.default`" in f for f in failures), failures)

    def test_a_write_on_a_delay_exchange_is_refused(self):
        failures = self.operator_failures(self.widen("write", "_delay$"))
        self.assertTrue(any("write COVERS `ordering-fulfilment-saga_delay`" in f for f in failures), failures)

    def test_any_configure_is_refused(self):
        failures = self.operator_failures(self.widen("configure", "_error$"))
        self.assertTrue(any("configure COVERS `ordering-commands_error`" in f for f in failures), failures)

    def test_a_write_short_of_an_endpoint_is_refused(self):
        def change(definitions):
            permission(definitions, gate.OPERATOR)["write"] = "_(error|skipped)$"
        failures = self.operator_failures(change)
        self.assertTrue(
            any("write does not cover `ordering-commands`, where a replay" in f for f in failures),
            failures)

    def test_a_read_short_of_a_skipped_queue_is_refused(self):
        def change(definitions):
            permission(definitions, gate.OPERATOR)["read"] = "_error$"
        failures = self.operator_failures(change)
        self.assertTrue(any("read does not cover `ordering-commands_skipped`" in f for f in failures), failures)

    def test_another_account_that_is_no_service_is_refused(self):
        definitions = real()
        definitions["users"].append({"name": "ops", "password_hash": "", "tags": []})
        definitions["permissions"].append({"user": "ops", "vhost": "/", "configure": "", "write": ".*", "read": ""})
        failures = run_against(definitions)
        self.assertTrue(any("ops: is neither" in f for f in failures), failures)


class OutsideThePlatform(unittest.TestCase):
    """What the cases for a service outside the platform share: one shipped example, judged as an adopter's file."""

    USER = "loyalty-svc"
    EXAMPLE = ""

    def example(self) -> dict:
        return json.loads((gate.HERE / self.EXAMPLE).read_text(encoding="utf-8"))

    def judge(self, *files: dict | str) -> list[str]:
        """The whole gate, given each file as an adopter gives it one."""
        original_failures = gate.failures
        gate.failures = []
        with tempfile.TemporaryDirectory() as directory:
            paths = []
            for index, file in enumerate(files):
                paths.append(Path(directory) / f"outside-{index}.json")
                paths[-1].write_text(file if isinstance(file, str) else json.dumps(file), encoding="utf-8")
            try:
                gate.main(paths)
                return list(gate.failures)
            finally:
                gate.failures = original_failures

    def named(self, name: str) -> dict:
        """The example renamed as the README has an adopter rename it."""
        return json.loads(json.dumps(self.example()).replace("loyalty", name))

    def widened(self, verb: str, alternative: str) -> list[str]:
        definitions = self.example()
        entry = permission(definitions, self.USER)
        entry[verb] = f"{entry[verb]}|{alternative}"
        return self.judge(definitions)

    def judged_unasked(self) -> list[str]:
        """The gate given no file, with this example granted too much."""
        broken = self.example()
        permission(broken, self.USER)["write"] = ".*"
        with tempfile.TemporaryDirectory() as directory:
            planted = Path(directory) / self.EXAMPLE
            planted.write_text(json.dumps(broken), encoding="utf-8")
            examples = [planted if path.name == self.EXAMPLE else path for path in gate.OUTSIDE_EXAMPLES]
            with mock.patch.object(gate, "OUTSIDE_EXAMPLES", examples):
                return run_against(real())


class AResponderOutsideThePlatform(OutsideThePlatform):
    """An adopter's holder of personal data: the grant to answer an erasure request, and nothing more (ADR-273)."""

    EXAMPLE = "outside-responder.json"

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

    def test_the_examples_go_with_privacy_and_not_before(self):
        gone = [gate.HERE / "no-such-responder.json", gate.HERE / "no-such-service.json"]
        absent = mock.patch.object(gate, "OUTSIDE_EXAMPLES", gone)
        removed = mock.patch.object(gate, "COMPLETIONS", "no-such-completions")
        with absent:
            failures = self.judge()
        self.assertEqual(
            [f"{path.name}: cannot be read as a definitions file" for path in gone],
            [f[: f.index(" file") + len(" file")] for f in failures])
        with removed:
            failures = self.judge()
        self.assertEqual(2, len(failures), failures)
        for example, failure in zip(gate.OUTSIDE_EXAMPLES, failures):
            self.assertIn(
                f"{example.name}: {self.USER} answers erasure requests, and no source declares "
                "['no-such-completions']",
                failure)
        with absent, removed:
            self.assertEqual([], self.judge())

    def test_a_renamed_contract_is_refused_rather_than_unread(self):
        with mock.patch.object(gate, "ERASURE_REQUESTS", ("PersonalDataEraseRequested",)):
            failures = self.judge()
        self.assertTrue(any("no source declares ['PersonalDataEraseRequested']" in f for f in failures), failures)


class AServiceOutsideThePlatform(OutsideThePlatform):
    """An adopter's service on the published blocks: its queues, its events, and the platform's it names (ADR-278)."""

    EXAMPLE = "outside-service.json"
    ORDERING = r"Common\.Contracts\.Ordering\.V1:"
    EVENTS = r"Common\.Contracts\.Ordering\.V2:"
    CONFIRMED = "Common.Contracts.Ordering.V2:OrderConfirmed"

    def grant(self, configure: str, write: str, read: str) -> dict:
        """The example under a grant of its own, each verb the alternatives beside the queues and the faults."""
        definitions = self.example()
        permission(definitions, self.USER).update(
            configure=f"^(loyalty-|MassTransit:{configure})",
            write=f"^(loyalty-|MassTransit:{write})",
            read=f"^(loyalty-|MassTransit:ReceiveFault${read})")
        return definitions

    def consumer(self, event: str) -> dict:
        return self.grant(f"|{event}$", "", f"|{event}$|MassTransit:Fault--{event}--$")

    def test_the_example_renamed_passes(self):
        self.assertEqual([], self.judge(self.example()))
        renamed = json.dumps(self.example()).replace("loyalty", "field-sales").replace("Loyalty", "FieldSales")
        self.assertEqual([], self.judge(json.loads(renamed), self.example()))

    def test_the_example_is_judged_with_no_file_given(self):
        failures = self.judged_unasked()
        self.assertTrue(any(f.startswith(f"{self.USER}: write COVERS") for f in failures), failures)

    def test_the_example_logs_nobody_in(self):
        self.assertEqual([""], [user["password_hash"] for user in self.example()["users"]])

    def test_each_part_stands_alone(self):
        own = r"|Loyalty\."
        interface = "|Common\\.Contracts:IIntegrationEvent$"
        cases = {
            "consumes one event": self.consumer(f"{self.EVENTS}OrderPlaced"),
            "publishes its own": self.grant(own + interface, own + interface, own + r"|MassTransit:Fault--Loyalty\."),
            "only its queues": self.grant("", "", ""),
        }
        for part, definitions in cases.items():
            with self.subTest(part):
                self.assertEqual([], self.judge(definitions))

    def test_a_part_granted_by_halves(self):
        own, publishing = "Loyalty.Anything:Anything", "publishing events of its own"
        event, name = self.CONFIRMED, f"|{self.EVENTS}OrderConfirmed"
        consumed = [
            ("configure", f"{name}$", event, f"consuming `{event}`"),
            ("read", f"{name}$", event, f"consuming `{event}`"),
            ("read", f"{name}--$", f"MassTransit:Fault--{event}--", f"consuming `{event}`")]
        cases = [
            *consumed,
            ("configure", r"|Loyalty\.", own, publishing),
            ("write", r"|Loyalty\.", own, publishing),
            ("read", r"|Loyalty\.", own, publishing),
            (
                "read",
                r"Loyalty\.|Common\.Contracts\.Ordering\.V2:OrderConfirmed--",
                f"MassTransit:Fault--{own}--",
                publishing),
            ("configure", r"|Common\.Contracts:IIntegrationEvent$", "Common.Contracts:IIntegrationEvent", publishing),
            ("write", r"|Common\.Contracts:IIntegrationEvent$", "Common.Contracts:IIntegrationEvent", publishing),
        ]
        for verb, cut, resource, why in cases:
            with self.subTest(verb=verb, resource=resource):
                definitions = self.example()
                entry = permission(definitions, self.USER)
                self.assertIn(cut, entry[verb], "the case, not the gate")
                kept = cut.partition("|")[2] if not cut.startswith("|") else ""
                entry[verb] = entry[verb].replace(cut, kept, 1)
                self.assertEqual(
                    [f"{self.USER}: {verb} does not cover `{resource}`, which {why} takes"],
                    self.judge(definitions))

    def test_no_platform_event_is_its_to_publish(self):
        for event in (self.CONFIRMED, "Common.Contracts.Ordering.V2:OrderPlaced"):
            with self.subTest(event):
                self.assertEqual(
                    [f"{self.USER}: write COVERS `{event}`, which nothing the grant is for takes"],
                    self.widened("write", f"^{re.escape(event)}$"))

    def test_a_grant_past_its_parts(self):
        cases = [
            ("read", f"^{self.ORDERING}", "Common.Contracts.Ordering.V1:"),
            ("read", r"^Common\.Contracts\.Ordering\.V2:OrderConfirmed", f"{self.CONFIRMED}Anything"),
            ("read", f"^{self.ORDERING}CancelOrder$", "Common.Contracts.Ordering.V1:CancelOrder"),
            ("configure", f"^{self.ORDERING}CancelOrder$", "Common.Contracts.Ordering.V1:CancelOrder"),
            ("read", "^Common.Contracts:IIntegrationEvent$", "Common.Contracts:IIntegrationEvent"),
            ("write", "^Common.Contracts:", "Common.Contracts:Anything"),
            ("write", "^ordering-commands$", "ordering-commands"),
            ("read", "^ordering-", "ordering-"),
            ("read", "^MassTransit:", "MassTransit:"),
            ("write", "^amq.default$", "amq.default"),
            ("write", r"^Ordering\.Infrastructure\.Messaging:", "Ordering.Infrastructure.Messaging:"),
        ]
        for verb, alternative, resource in cases:
            with self.subTest(verb=verb, alternative=alternative):
                failures = self.widened(verb, alternative)
                self.assertTrue(
                    any(f.startswith(f"{self.USER}: {verb} COVERS `{resource}") for f in failures),
                    failures)

    def test_a_name_no_probe_reaches(self):
        # A misspelt event, one the platform no longer declares, and another outside service's message named exactly.
        cases = [
            ("read", f"^{self.ORDERING}OrderConfirmd$", "OrderConfirmd"),
            ("configure", r"^Common\.Contracts\.Ordering\.V9:OrderConfirmed$", "V9"),
            ("write", r"^Rewards\.Contracts\.V1:PointsEarned$", "Rewards"),
        ]
        for verb, alternative, word in cases:
            with self.subTest(verb=verb, alternative=alternative):
                failures = self.widened(verb, alternative)
                self.assertEqual(1, len(failures), failures)
                self.assertTrue(failures[0].startswith(f"{self.USER}: {verb} names `"), failures)
                self.assertIn(word, failures[0])

    def test_a_name_recombined_from_the_grants_own_words(self):
        # No probe covers these, and every word of them is one the grant already holds.
        for alternative in ("^Common:Contracts$", "^privacy-Contracts$", r"^Contracts\.Common:", "^MassTransit-"):
            for verb in ("configure", "write", "read"):
                with self.subTest(verb=verb, alternative=alternative):
                    failures = self.widened(verb, alternative)
                    self.assertEqual(1, len(failures), failures)
                    self.assertTrue(failures[0].startswith(f"{self.USER}: {verb} names `"), failures)

    def test_a_branch_that_cannot_be_compared_is_refused(self):
        for alternative in ("^Common.privacy$", "^privacyx?-completions$", "^[p]rivacy$"):
            with self.subTest(alternative):
                failures = self.widened("write", alternative)
                self.assertEqual(1, len(failures), failures)
                self.assertTrue(failures[0].startswith(f"{self.USER}: write cannot be compared"), failures)

    def test_a_branch_open_on_the_left_is_not_an_owed_name(self):
        # Only the `^` says where a name starts: `xloyalty-` is another service's, and no probe holds it.
        for alternative, branch in (("privacy-completions$", "privacy-completions$"), ("(x|^)loyalty-", "xloyalty-")):
            with self.subTest(alternative):
                failures = self.widened("write", alternative)
                self.assertEqual(1, len(failures), failures)
                self.assertTrue(failures[0].startswith(f"{self.USER}: write names `{branch}`,"), failures)

    def test_a_group_is_compared_as_the_names_it_spells(self):
        definitions = self.example()
        entry = permission(definitions, self.USER)
        entry["write"] = "^(loyalty-(privacy$|)|MassTransit:)|^(privacy-(completions)$)|" + entry["write"]
        self.assertEqual([], self.judge(definitions))

    def test_another_outside_services_messages(self):
        other = json.loads(json.dumps(self.example()).replace("loyalty", "rewards").replace("Loyalty", "Rewards"))
        for verb in ("configure", "write", "read"):
            wide = self.example()
            entry = permission(wide, self.USER)
            entry[verb] = rf"{entry[verb]}|^Rewards\."
            for files in ((wide, other), (other, wide)):
                with self.subTest(verb=verb, first=files[0]["users"][0]["name"]):
                    self.assertEqual(
                        [f"{self.USER}: {verb} COVERS `Rewards.Anything:Anything`, which nothing the grant is for "
                         "takes"],
                        self.judge(*files))

    POINTS = "Rewards.Contracts.V1:PointsEarned"

    def inside(self, entry: dict, verb: str, alternative: str) -> None:
        """One more branch of the grant's own group."""
        entry[verb] = f"{entry[verb][:-1]}|{alternative})"

    def publisher(self) -> dict:
        return json.loads(json.dumps(self.example()).replace("loyalty", "rewards").replace("Loyalty", "Rewards"))

    def test_another_outside_services_event_is_heard_when_its_file_is_given(self):
        reader = self.consumer(re.escape(self.POINTS))
        for files in ((reader, self.publisher()), (self.publisher(), reader)):
            with self.subTest(first=files[0]["users"][0]["name"]):
                self.assertEqual([], self.judge(*files))

    def test_an_event_nobody_given_publishes_is_refused(self):
        reader = self.consumer(re.escape(self.POINTS))
        quiet = self.publisher()
        permission(quiet, "rewards-svc").update(
            configure="^(rewards-|MassTransit:)",
            write="^(rewards-|MassTransit:)",
            read="^(rewards-|MassTransit:ReceiveFault$)")
        for files in ((reader,), (reader, quiet)):
            with self.subTest(files=len(files)):
                failures = self.judge(*files)
                self.assertEqual(
                    [f"{self.USER}: {verb} names" for verb in ("configure", "read")],
                    [f[: f.index(" names") + len(" names")] for f in failures])

    def test_a_grant_past_the_event_it_hears(self):
        cases = [
            ("write", f"^{re.escape(self.POINTS)}$", self.POINTS),
            ("read", f"^{re.escape(self.POINTS)}", f"{self.POINTS}Anything"),
            ("read", r"^Rewards\.", "Rewards.Anything:Anything"),
        ]
        for verb, alternative, resource in cases:
            with self.subTest(verb=verb, alternative=alternative):
                reader = self.consumer(re.escape(self.POINTS))
                self.inside(permission(reader, self.USER), verb, alternative)
                self.assertIn(
                    f"{self.USER}: {verb} COVERS `{resource}`, which nothing the grant is for takes",
                    self.judge(reader, self.publisher()))

    def test_an_event_whose_name_the_pattern_leaves_open_is_refused(self):
        event = re.escape(self.POINTS)
        for tail in (".?", "s?"):
            with self.subTest(tail=tail):
                failures = self.judge(self.consumer(f"{event}{tail}"), self.publisher())
                self.assertEqual(
                    [f"{self.USER}: {verb} cannot be compared" for verb in ("configure", "read")],
                    [f[: f.index(" compared") + len(" compared")] for f in failures])

    def test_a_pattern_built_of_a_heard_events_words_is_refused(self):
        space = r"Rewards\.Contracts\.V1:"
        tails = [f"^{space}{tail}" for tail in (r"(?!PointsEarned).+$", "." * 12 + "$", "PointsEarned.?$")]
        spelled = [
            r"^Rewards[.]Contracts[.]V1:(?!PointsEarned).+$",
            r"^(Rewards)\.Contracts\.V1:(?!PointsEarned).+$",
            r"Contracts\.V1:(?!PointsEarned).+$",
            r"V1:(?!PointsEarned).+$"]
        for alternative in (*tails, *spelled):
            for verb in ("configure", "write", "read"):
                with self.subTest(verb=verb, alternative=alternative):
                    reader = self.consumer(re.escape(self.POINTS))
                    self.inside(permission(reader, self.USER), verb, alternative)
                    failures = self.judge(reader, self.publisher())
                    self.assertTrue(any(f.startswith(f"{self.USER}: {verb} ") for f in failures), failures)

    def test_a_branch_open_on_the_left_is_refused_beside_a_heard_event(self):
        for verb in ("configure", "write", "read"):
            for alternative in ("PointsEarned$", r"V1:PointsEarned$"):
                reader = self.consumer(re.escape(self.POINTS))
                entry = permission(reader, self.USER)
                entry[verb] = f"{entry[verb]}|{alternative}"
                with self.subTest(verb=verb, alternative=alternative):
                    failures = self.judge(reader, self.publisher())
                    self.assertTrue(any(f.startswith(f"{self.USER}: {verb} hears") for f in failures), failures)

    def test_a_namespace_outside_a_full_name_is_refused(self):
        space = r"Rewards\.Contracts\."
        for verb in ("configure", "write", "read"):
            for alternative in (f"{space}V2:", f"MassTransit:Fault--{space}V1:", r"(Rewards)\.Contracts"):
                with self.subTest(verb=verb, alternative=alternative):
                    reader = self.consumer(re.escape(self.POINTS))
                    self.inside(permission(reader, self.USER), verb, alternative)
                    failures = self.judge(reader, self.publisher())
                    self.assertTrue(
                        any(f.startswith(f"{self.USER}: {verb} spells `Rewards.`") for f in failures),
                        failures)

    def test_another_services_event_is_owed_whole(self):
        event = re.escape(self.POINTS)
        for verb, cut, resource in (
            ("configure", f"|{event}$", self.POINTS),
            ("read", f"|MassTransit:Fault--{event}--$", f"MassTransit:Fault--{self.POINTS}--")
        ):
            with self.subTest(verb=verb):
                reader = self.consumer(event)
                entry = permission(reader, self.USER)
                self.assertIn(cut, entry[verb], "the case, not the gate")
                entry[verb] = entry[verb].replace(cut, "")
                self.assertEqual(
                    [f"{self.USER}: {verb} does not cover `{resource}`, which consuming `{self.POINTS}` takes"],
                    self.judge(reader, self.publisher()))

    def test_a_grant_that_writes_nothing_of_its_own_is_asked_to_publish_nothing(self):
        interface = "|Common\\.Contracts:IIntegrationEvent$"
        reader = self.consumer(f"{self.EVENTS}OrderPlaced")
        entry = permission(reader, self.USER)
        entry["configure"] = entry["configure"][:-1] + interface + ")"
        self.assertEqual(
            [f"{self.USER}: configure COVERS `Common.Contracts:IIntegrationEvent`, which nothing the grant is for "
             "takes"],
            self.judge(reader))

    def test_two_names_on_one_namespace(self):
        def named(name: str) -> dict:
            return json.loads(json.dumps(self.example()).replace("loyalty", name).replace("Loyalty", "Field1"))

        self.assertEqual([], self.judge(named("field-1")))
        failures = self.judge(named("field-1"), named("field1"))
        self.assertTrue(any("are both under `Field1.`" in f for f in failures), failures)

    def test_a_name_whose_namespace_is_the_platforms(self):
        for name, held in (("common", "Common.Contracts"), ("web", "Web.Bff.")):
            with self.subTest(name):
                text = json.dumps(self.example()).replace("loyalty", name).replace("Loyalty", name.capitalize())
                failures = self.judge(json.loads(text))
                self.assertTrue(any(f"{name}-svc: write COVERS `{held}" in f for f in failures), failures)

    def test_a_consumer_is_judged_without_privacy(self):
        with (
            mock.patch.object(gate, "COMPLETIONS", "no-such-completions"),
            mock.patch.object(gate, "OUTSIDE_EXAMPLES", [])
        ):
            self.assertEqual([], self.judge(self.consumer(f"{self.EVENTS}OrderPlaced")))

    def test_events_that_could_not_be_read_are_refused(self):
        with mock.patch.object(gate, "INTERFACE_EXCHANGE", "Common.Contracts:INothingImplementsThis"):
            failures = self.judge()
        self.assertTrue(any("found no integration event" in f for f in failures), failures)


class APickingServiceOutsideThePlatform(OutsideThePlatform):
    """An adopter's picking service: the queue that takes its two commands, and no other of Ordering's (ADR-338)."""

    EXAMPLE = "outside-picking.json"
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
        broken = self.example()
        permission(broken, self.USER)["write"] = ".*"
        with tempfile.TemporaryDirectory() as directory:
            planted = Path(directory) / self.EXAMPLE
            planted.write_text(json.dumps(broken), encoding="utf-8")
            with mock.patch.object(gate, "PICKING_EXAMPLE", planted):
                failures = run_against(real())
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
        definitions = AServiceOutsideThePlatform("example").example()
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

    def test_a_platform_service_may_send_there_beside_it(self):
        definitions = real()
        entry = permission(definitions, "shipping-svc")
        for verb in ("configure", "write"):
            self.assertIn(f"|{gate.COMPLETIONS}$|", entry[verb], "the case, not the gate")
            entry[verb] = entry[verb].replace(gate.COMPLETIONS, gate.PICKING)
        self.assertEqual(
            [],
            run_with_sources(
                definitions,
                f'new("exchange:{gate.COMPLETIONS}")',
                f'new("exchange:{gate.PICKING}")',
                under="/Shipping.Infrastructure/"))


if __name__ == "__main__":
    unittest.main()
