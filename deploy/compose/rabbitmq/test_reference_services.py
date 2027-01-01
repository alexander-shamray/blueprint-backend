# Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Privacy, Receipts, Shipping
"""What the gate says of the reference services' accounts, apart so that the rest of the suite stands without them."""

from __future__ import annotations

import json
import re
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from test_check_permissions import OutsideThePlatform, gate, permission, real, run_against, run_with_sources


class TheGateIsLookingAtSomething(unittest.TestCase):
    """The subject, before any case that relies on it."""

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
    """ADR-036's property. Each of these is the exploit, re-opened one way."""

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

    def test_the_probes_are_the_names_the_source_declares(self):
        # The subject: names read from the tree, not a list beside it.
        directories = gate.messaging_dirs()
        names = gate.declared_names([
            *gate.CONTRACTS.rglob("*.cs"),
            *(path for directory in directories.values() for path in directory.glob("*.cs"))])
        self.assertIn("OrderPlaced", names["Common.Contracts.Ordering.V2:"])
        self.assertIn("PaymentAuthorisationExpired", names["Ordering.Infrastructure.Messaging:"])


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

    def test_an_interpolated_address_no_constant_answers_is_refused(self):
        failures = run_with_sources(real(), "{DependencyInjection.ProposalTimersQueue}", "{Elsewhere.NoSuchQueue}")
        self.assertEqual(1, len(failures), failures)
        self.assertIn("Ordering.Infrastructure: an address interpolates `NoSuchQueue`", failures[0])
        self.assertIn("ordering-proposal-timers", gate.addressed(gate.messaging_dirs()["Ordering"], "queue"))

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


class ConfigureAndReadAreBoundedToo(unittest.TestCase):
    """Each account declares and binds its own context and the ones its Messaging code names, and no others."""

    def failures_with(self, user: str, verb: str, change) -> list[str]:
        definitions = real()
        entry = permission(definitions, user)
        before = entry[verb]
        entry[verb] = change(before)
        self.assertNotEqual(before, entry[verb], "the case, not the gate")
        return run_against(definitions)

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


class TheAccountsThemselves(unittest.TestCase):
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


class AServiceThatPublishesNothing(unittest.TestCase):
    """The selector check 3 reads, over trees of its own and over the repository's."""

    def test_the_selector_finds_a_publisher_in_the_repository(self):
        # The floor: a glob that matched nothing would call every service a pure consumer.
        self.assertTrue(any(gate.publishes(name) for name in gate.messaging_dirs()))


class AHostsMessagingIsReadToo(unittest.TestCase):
    """The second glob in `messaging_dirs`, over a host tree of its own (ADR-051)."""

    def test_the_services_are_still_read_beside_a_host(self):
        with tempfile.TemporaryDirectory() as directory, mock.patch.object(gate, "HOSTS", Path(directory)):
            self.assertIn("Catalog", gate.messaging_dirs())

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


class AServiceOutsideThePlatform(OutsideThePlatform):
    """An adopter's service on the published blocks: its queues, its events, and the platform's it names (ADR-278)."""

    EXAMPLE = "outside-service.json"
    HELD_AS = "OUTSIDE_EXAMPLE"
    ORDERING = r"Common\.Contracts\.Ordering\.V1:"
    EVENTS = r"Common\.Contracts\.Ordering\.V2:"
    CONFIRMED = "Common.Contracts.Ordering.V2:OrderConfirmed"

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

    def test_a_name_whose_namespace_is_the_platforms(self):
        for name, held in (("common", "Common.Contracts"), ("web", "Web.Bff.")):
            with self.subTest(name):
                text = json.dumps(self.example()).replace("loyalty", name).replace("Loyalty", name.capitalize())
                failures = self.judge(json.loads(text))
                self.assertTrue(any(f"{name}-svc: write COVERS `{held}" in f for f in failures), failures)


if __name__ == "__main__":
    unittest.main()
