# Removed with: Payments
"""The Payments scenarios against the runbooks, the rules and the sources they quote. No Docker.

    cd tools/game-day && py -3.14 -m unittest test_payments
"""

import re
import unittest
from unittest import mock

import harness
import runbook_coverage as coverage
from scenarios import payment_capture_failed as capture
from scenarios import payment_collection_overdue as collection
from scenarios import payment_notifications_refused as refused
from scenarios import payment_pending as pending
from scenarios import payment_reconciliation_faults as faults
from scenarios import payment_refund_overdue as refund
from scenarios import payment_review as review

PAYMENTS = harness.ROOT / "src" / "Services" / "Payments"
RULES = harness.ROOT / "deploy" / "observability" / "alerts" / "platform-alerts.yaml"


def squash(text):
    return re.sub(r"\s+", " ", text).strip()


def runbook(name):
    return (harness.ROOT / "docs" / "runbooks" / name).read_text(encoding="utf-8")


def source(*parts):
    return PAYMENTS.joinpath(*parts).read_text(encoding="utf-8")


def rule(alert):
    return RULES.read_text(encoding="utf-8").split(f"alert: {alert}\n", 1)[1].split("- alert:", 1)[0]


class World:
    """A stack that answers what a first step asks, and records what a cause sends."""

    def __init__(self, sql="", lines=(), named=(), rows=(), status=401, series=True, routed=True):
        self.sql, self.lines, self.named, self.rows, self.status, self.series = sql, lines, named, rows, status, series
        self.routed = routed
        self.sent, self.searches, self.queries = [], [], []
        outer = self

        class Compose:
            def exec_sql(self, sql, database="Ordering"):
                outer.sent.append((database, sql))
                return outer.sql

        class Logs:
            def search(self, service, pattern, since, exception=None):
                outer.searches.append((service, pattern, exception))
                return list(outer.named if exception else outer.lines)

        class Alerts:
            def query(self, expression):
                outer.queries.append(expression)
                return list(outer.rows) if "increase" in expression else ([{}] if outer.series else [])

        class Ingress:
            def unsigned(self, channel):
                outer.sent.append(("unsigned", channel))
                return outer.status

        class Broker:
            def open(self):
                outer.sent.append(("broker", "open"))

            def close(self):
                outer.sent.append(("broker", "close"))

            def publish(self, exchange, message_type, message):
                outer.sent.append((exchange, message_type, message))
                if not outer.routed:
                    raise harness.GameDayError("not routed")
                return "sent-1"

        self.world = harness.World(
            Compose(),
            Alerts(),
            None,
            Logs(),
            lambda message: None,
            broker=Broker(),
            ingress=Ingress())


class Plants(unittest.TestCase):
    def test_each_plants_one_intent_by_its_own_id_and_removes_only_it(self):
        ids = set()
        for module in (pending, review, faults):
            with self.subTest(module.RUNBOOK):
                stack = World()
                module.cause(stack.world)
                module.restore(stack.world)
                (database, plant), (_, remove) = stack.sent
                self.assertEqual("Payments", database)
                self.assertIn(f"('{module.ORDER_ID}', N'Pending',", plant)
                self.assertEqual(f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{module.ORDER_ID}';", remove)
                ids.add(module.ORDER_ID)
        self.assertEqual(3, len(ids), "a restore that deleted another scenario's row would hide its finding")

    def test_every_planted_column_is_one_the_table_has(self):
        model = source("Payments.Infrastructure", "Persistence", "Migrations", "PaymentsDbContextModelSnapshot.cs")
        entity = model.split('Entity("Payments.Domain.Intents.PaymentIntent"', 1)[1].split("b.HasKey", 1)[0]
        mapped = set(re.findall(r'b\.Property<[^>]+>\("(\w+)"\)', entity)) | set(
            re.findall(r'\.HasColumnName\("(\w+)"\)', entity))
        for module in (pending, review, faults):
            with self.subTest(module.RUNBOOK):
                columns = re.search(r"\(([\w, \n]+)\)\s+VALUES", module._PLANT).group(1)
                self.assertLessEqual({column.strip() for column in columns.split(",")}, mapped)

    def test_a_planted_intent_is_old_enough_to_be_claimed(self):
        options = source("Payments.Infrastructure", "Reconciliation", "ReconciliationOptions.cs")
        self.assertRegex(options, r"PendingAge \{ get; set; \} = TimeSpan\.FromMinutes\(2\);")
        for module in (review, faults):
            self.assertIn("DATEADD(minute, -10, SYSDATETIMEOFFSET())", module._PLANT)


class Pending(unittest.TestCase):
    def test_the_rule_reads_the_bound_the_histogram_exports_and_the_plant_is_past_it(self):
        metrics = source("Payments.Infrastructure", "Reconciliation", "ReconciliationMetrics.cs")
        hours = int(re.search(r"Overdue = TimeSpan\.FromHours\((\d+)\);", metrics).group(1))
        self.assertIn("Overdue.TotalSeconds", metrics.split("HistogramBucketBoundaries", 1)[1].split("]", 1)[0])
        self.assertEqual(hours * 3600, int(re.search(r"\) > (\d+)\n", rule(pending.ALERT)).group(1)))
        self.assertGreater(pending.AGE_HOURS, hours)
        self.assertIn(f"DATEADD(hour, -{hours}, SYSDATETIMEOFFSET())", pending._OVERDUE)

    def test_the_rule_scales_every_bucket_alike(self):
        """`increase` scales a bucket that began at none less, and a bucket above it then reads as filled."""
        self.assertIn("(delta(payments_reconciliation_pending_age_seconds_bucket[30m]))", rule(pending.ALERT))

    def test_the_reference_is_one_the_simulator_reads_as_pending(self):
        mapping = (harness.ROOT / "deploy/compose/psp-simulator/mappings/get-pending-display.json").read_text(
            encoding="utf-8")
        self.assertIn('"/v2/payments/psp_04_*"', mapping)
        self.assertIn('\\"status\\":\\"pending\\"', mapping)
        self.assertIn("N'psp_04_gameday'", pending._PLANT)

    def test_the_query_is_the_runbooks(self):
        self.assertIn(squash(pending._OVERDUE), squash(runbook(pending.RUNBOOK)))

    def test_the_first_step_needs_the_planted_row_with_no_cancellation(self):
        row = f"{pending.ORDER_ID.upper()}|default|psp_04_gameday|42.1000|EUR|2026-12-06|2026-12-06|1|NULL|"
        self.assertTrue(pending.first_step(World(sql=row + "NULL").world)[0])
        self.assertFalse(pending.first_step(World(sql=row + "2026-12-06 10:00").world)[0])
        self.assertFalse(pending.first_step(World(sql="").world)[0])


class RefundOverdue(unittest.TestCase):
    def test_it_plants_one_payment_and_one_refund_and_removes_only_them(self):
        stack = World()
        refund.cause(stack.world)
        refund.restore(stack.world)
        (database, payment), (_, planted), (_, remove) = stack.sent
        self.assertEqual("Payments", database)
        self.assertIn(f"('{refund.ORDER_ID}', N'Captured',", payment)
        self.assertIn(f"('{refund.REFUND_ID}', '{refund.ORDER_ID}', 'Refund', 'Accepted',", planted)
        self.assertEqual(
            [
                ("payments.Refunds", "RefundId", refund.REFUND_ID),
                ("payments.PaymentIntents", "OrderId", refund.ORDER_ID)],
            re.findall(r"DELETE FROM ([\w.]+) WHERE (\w+) = '([0-9a-f-]+)';", remove))
        self.assertNotIn(refund.ORDER_ID, {module.ORDER_ID for module in (pending, review, faults)})

    def test_every_planted_column_is_one_its_table_has(self):
        model = source("Payments.Infrastructure", "Persistence", "Migrations", "PaymentsDbContextModelSnapshot.cs")
        for name, plant in (("Intents.PaymentIntent", refund._PLANT_PAYMENT), ("Refunds.Refund", refund._PLANT_REFUND)):
            with self.subTest(name):
                entity = model.split(f'Entity("Payments.Domain.{name}"', 1)[1].split("b.HasKey", 1)[0]
                mapped = set(re.findall(r'b\.Property<[^>]+>\("(\w+)"\)', entity)) | set(
                    re.findall(r'\.HasColumnName\("(\w+)"\)', entity))
                columns = re.search(r"\(([\w, \n]+)\)\s+VALUES", plant).group(1)
                self.assertLessEqual({column.strip() for column in columns.split(",")}, mapped)

    def test_the_plant_is_past_the_options_age_and_the_query_names_it(self):
        options = source("Payments.Infrastructure", "Reconciliation", "ReconciliationOptions.cs")
        days = int(re.search(r"RefundOverdueAge \{ get; set; \} = TimeSpan\.FromDays\((\d+)\);", options).group(1))
        self.assertGreater(refund.AGE_DAYS, days)
        self.assertIn(f"DATEADD(day, -{days}, SYSDATETIMEOFFSET())", refund._OVERDUE)

    def test_the_reference_is_one_the_simulator_reads_with_no_refund(self):
        mapping = (harness.ROOT / "deploy/compose/psp-simulator/mappings/get-captured.json").read_text(encoding="utf-8")
        self.assertIn('"/v2/payments/psp_06_*"', mapping)
        self.assertIn('\\"refunds\\":[]', mapping)
        self.assertIn("N'psp_06_gameday'", refund._PLANT_PAYMENT)
        self.assertIn("N'psp_06_gameday'", refund._PLANT_REFUND)

    def test_the_query_is_the_runbooks_and_the_gauge_the_rules(self):
        self.assertIn(squash(refund._OVERDUE), squash(runbook(refund.RUNBOOK)))
        metrics = source("Payments.Infrastructure", "Reconciliation", "ReconciliationMetrics.cs")
        self.assertIn('"payments.refunds.overdue"', metrics)
        self.assertIn("(payments_refunds_overdue) > 0", rule(refund.ALERT))
        self.assertIn("Overdue-refund gauge read failed", metrics)
        self.assertIn("Overdue-refund gauge read failed", runbook(refund.RUNBOOK))

    def test_the_first_step_needs_the_planted_refund_and_its_captured_payment(self):
        row = (f"{refund.REFUND_ID.upper()}|{refund.ORDER_ID.upper()}|10.0000|EUR|gameday|2026-12-01|default|"
               "psp_06_gameday|Captured|2026-12-07|1")
        self.assertTrue(refund.first_step(World(sql=row).world)[0])
        self.assertFalse(refund.first_step(World(sql=row.replace("Captured", "NULL")).world)[0])
        self.assertFalse(refund.first_step(World(sql="").world)[0])


class CollectionOverdue(unittest.TestCase):
    def test_it_plants_one_payment_and_removes_only_it(self):
        stack = World()
        collection.cause(stack.world)
        collection.restore(stack.world)
        (database, plant), (_, remove) = stack.sent
        self.assertEqual("Payments", database)
        self.assertIn(f"('{collection.ORDER_ID}', N'OnDelivery',", plant)
        self.assertEqual(f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{collection.ORDER_ID}';", remove)
        self.assertNotIn(
            collection.ORDER_ID,
            {module.ORDER_ID for module in (pending, review, faults, refund, capture)})

    def test_every_planted_column_is_one_the_table_has_and_no_check_is_owed(self):
        model = source("Payments.Infrastructure", "Persistence", "Migrations", "PaymentsDbContextModelSnapshot.cs")
        entity = model.split('Entity("Payments.Domain.Intents.PaymentIntent"', 1)[1].split("b.HasKey", 1)[0]
        mapped = set(re.findall(r'b\.Property<[^>]+>\("(\w+)"\)', entity)) | set(
            re.findall(r'\.HasColumnName\("(\w+)"\)', entity))
        columns = {column.strip() for column in
                   re.search(r"\(([\w, \n]+)\)\s+VALUES", collection._PLANT).group(1).split(",")}
        self.assertLessEqual(columns, mapped)
        self.assertNotIn("NextCheckAt", columns)

    def test_the_plant_is_past_the_options_age_and_the_query_names_it(self):
        options = source("Payments.Infrastructure", "Reconciliation", "ReconciliationOptions.cs")
        days = int(re.search(r"CollectionOverdueAge \{ get; set; \} = TimeSpan\.FromDays\((\d+)\);", options).group(1))
        self.assertGreater(collection.AGE_DAYS, days)
        self.assertIn(f"DATEADD(day, -{days}, SYSDATETIMEOFFSET())", collection._OVERDUE)

    def test_the_query_is_the_runbooks_and_the_gauge_the_rules(self):
        self.assertIn(squash(collection._OVERDUE), squash(runbook(collection.RUNBOOK)))
        metrics = source("Payments.Infrastructure", "Reconciliation", "ReconciliationMetrics.cs")
        self.assertIn('"payments.collections.overdue"', metrics)
        self.assertIn("(payments_collections_overdue) > 0", rule(collection.ALERT))
        self.assertIn("Overdue-collection gauge read failed", metrics)
        self.assertIn("Overdue-collection gauge read failed", runbook(collection.RUNBOOK))

    def test_the_first_step_needs_the_planted_payment(self):
        row = f"{collection.ORDER_ID.upper()}|default|42.1000|EUR|2026-11-24"
        self.assertTrue(collection.first_step(World(sql=row).world)[0])
        self.assertFalse(collection.first_step(World(sql=row.replace("A6|", "A7|")).world)[0])
        self.assertFalse(collection.first_step(World(sql="").world)[0])


class CaptureFailed(unittest.TestCase):
    def test_it_plants_one_payment_asks_for_its_capture_once_and_clears_the_password(self):
        stack = World()
        capture.cause(stack.world)
        (database, plant), opened, sent, closed = stack.sent
        self.assertEqual("Payments", database)
        self.assertIn(f"('{capture.ORDER_ID}', N'Authorised', 42.10, 'EUR',", plant)
        self.assertEqual((("broker", "open"), ("broker", "close")), (opened, closed))
        self.assertEqual(
            (capture.ENDPOINT, capture.MESSAGE_TYPE, {"orderId": capture.ORDER_ID, "amount": 42.10, "currency": "EUR"}),
            sent)
        self.assertNotIn(capture.ORDER_ID, {module.ORDER_ID for module in (pending, review, faults, refund)})

    def test_a_publish_that_was_not_routed_still_clears_the_password(self):
        stack = World(routed=False)
        with self.assertRaises(harness.GameDayError):
            capture.cause(stack.world)
        self.assertEqual(("broker", "close"), stack.sent[-1])

    def test_restore_removes_the_payment_and_the_review_it_raised_and_nothing_wider(self):
        stack = World()
        capture.restore(stack.world)
        self.assertEqual(
            [
                ("Payments", f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{capture.ORDER_ID}';"),
                ("Ordering", f"DELETE FROM ordering.OrderReviews WHERE OrderId = '{capture.ORDER_ID}';")],
            stack.sent)

    def test_every_planted_column_is_one_the_table_has_and_no_check_is_owed(self):
        model = source("Payments.Infrastructure", "Persistence", "Migrations", "PaymentsDbContextModelSnapshot.cs")
        entity = model.split('Entity("Payments.Domain.Intents.PaymentIntent"', 1)[1].split("b.HasKey", 1)[0]
        mapped = set(re.findall(r'b\.Property<[^>]+>\("(\w+)"\)', entity)) | set(
            re.findall(r'\.HasColumnName\("(\w+)"\)', entity))
        columns = {column.strip() for column in
                   re.search(r"\(([\w, \n]+)\)\s+VALUES", capture._PLANT).group(1).split(",")}
        self.assertLessEqual(columns, mapped)
        self.assertNotIn("NextCheckAt", columns)

    def test_the_message_is_the_contracts_and_the_endpoint_the_hosts(self):
        contract = (harness.ROOT / "src/BuildingBlocks/Common.Contracts/Payments/V1/Commands.cs").read_text(
            encoding="utf-8")
        self.assertIn("namespace Common.Contracts.Payments.V1;", contract)
        self.assertIn("record CapturePayment(Guid OrderId, decimal Amount, string Currency);", contract)
        self.assertIn(
            f'CommandsQueue = "{capture.ENDPOINT}";',
            source("Payments.Infrastructure", "Messaging", "DependencyInjection.cs"))

    def test_the_reference_is_one_the_simulator_declines_the_capture_of(self):
        mapping = (harness.ROOT / "deploy/compose/psp-simulator/mappings/capture-declined.json").read_text(
            encoding="utf-8")
        self.assertIn('"/v2/payments/psp_07_*/capture"', mapping)
        self.assertIn(f'"code": "{capture.REASON}"', mapping)
        self.assertIn("N'psp_07_gameday'", capture._PLANT)

    def test_the_rule_counts_the_ends_that_took_no_money_of_the_counter_the_host_records(self):
        outcomes = dict(re.findall(
            r'const string (\w+) = "(\w+)";',
            source("Payments.Application", "Intents", "TakeCapture", "TakeCaptureCommand.cs")))
        self.assertEqual({"Captured", "Declined", "Voided", "Unchanged"}, set(outcomes))
        matched = set(re.findall(r'payments_captures_total\{outcome=~"([\w|]+)"', rule(capture.ALERT)))
        self.assertEqual({f"{outcomes['Declined']}|{outcomes['Voided']}"}, matched)
        self.assertIn(
            '"payments.captures"',
            source("Payments.Application", "Intents", "CapturePayment", "CaptureMetrics.cs"))

    def test_the_query_and_the_log_line_are_the_runbooks(self):
        self.assertIn(squash(capture._REFUSED), squash(runbook(capture.RUNBOOK)))
        self.assertIn("The capture for order … of payment … failed", squash(runbook(capture.RUNBOOK)))
        self.assertIn(
            "The capture for order {OrderId} of payment {Reference} failed",
            source("Payments.Application", "Intents", "TakeCapture", "TakeCaptureHandler.cs"))

    def test_the_first_step_needs_the_planted_payment_refused_for_the_simulators_reason(self):
        row = (f"{capture.ORDER_ID.upper()}|Authorised|default|psp_07_gameday|42.1000|EUR|2026-12-07 10:00|"
               f"{capture.REASON}")
        self.assertTrue(capture.first_step(World(sql=row).world)[0])
        self.assertFalse(capture.first_step(World(sql=row.replace("Authorised", "Captured")).world)[0])
        self.assertFalse(capture.first_step(World(sql=row.replace(capture.REASON, "authorisation_voided")).world)[0])
        self.assertFalse(capture.first_step(World(sql="").world)[0])


class Review(unittest.TestCase):
    def test_the_plant_is_not_the_money_the_simulator_holds(self):
        mapping = (harness.ROOT / "deploy/compose/psp-simulator/mappings/get.json").read_text(encoding="utf-8")
        self.assertIn('\\"status\\":\\"authorised\\",\\"authorisedMinor\\":4210', mapping)
        self.assertIn("N'Pending', 1.00, 'EUR'", review._PLANT)

    def test_the_pattern_is_the_runbooks_and_the_three_sources(self):
        self.assertIn(review.NOT_APPLIED, runbook(review.RUNBOOK))
        applied, found, unreturned = review.NOT_APPLIED.split("|")
        self.assertIn(
            unreturned,
            source("Payments.Application", "Reconciliation", "RecordLateReturn", "RecordLateReturnHandler.cs"))
        self.assertIn(
            applied,
            source("Payments.Application", "Reconciliation", "ApplyProviderStatus", "ApplyProviderStatusHandler.cs"))
        self.assertIn(found, source("Payments.Infrastructure", "Reconciliation", "ReconciliationWorker.cs"))

    def test_the_first_step_needs_a_line_that_names_the_planted_order(self):
        line = f"The provider holds the payment for order {review.ORDER_ID} as authorised, which was not applied"
        stack = World(lines=[line])
        self.assertTrue(review.first_step(stack.world)[0])
        self.assertEqual("Payments.Worker", stack.searches[0][0])
        self.assertFalse(review.first_step(World(lines=[line.replace(review.ORDER_ID, "another")]).world)[0])
        self.assertFalse(review.first_step(World().world)[0])

    def test_the_rule_counts_every_outcome_the_code_says_is_for_a_person(self):
        outcomes = source("Payments.Application", "Reconciliation", "ReconciliationOutcomes.cs")
        names = re.search(r"IsForAPerson\(string outcome\) => outcome is ([\w ]+);", outcomes).group(1).split(" or ")
        codes = {re.search(rf'const string {name} = "(\w+)";', outcomes).group(1) for name in names}
        matched = set(re.search(r'outcome=~"([\w|]+)"', rule(review.ALERT)).group(1).split("|"))
        self.assertEqual({"mismatch", "conflict", "unapplied", "unreturned"}, codes)
        self.assertEqual(codes, matched)


class Faults(unittest.TestCase):
    def test_the_channel_is_one_compose_does_not_configure(self):
        compose = (harness.ROOT / "deploy/compose/services/payments.yml").read_text(encoding="utf-8")
        self.assertIn("Payments__Channels__default__BaseUrl", compose)
        self.assertNotIn(f"Payments__Channels__{faults.CHANNEL}__", compose)
        self.assertIn(f"'{faults.CHANNEL}', N'psp_gameday_fault'", faults._PLANT)

    def test_the_pattern_and_the_exception_are_the_runbooks_and_the_sources(self):
        self.assertIn(faults.CHECK_FAULTED, runbook(faults.RUNBOOK))
        self.assertIn("No payment channel named … is configured", runbook(faults.RUNBOOK))
        worker = source("Payments.Infrastructure", "Reconciliation", "ReconciliationWorker.cs")
        self.assertIn("Reconciling the payment for order {OrderId} on channel {Channel} failed;", worker)
        self.assertIn("Reconciling the payment for order {OrderId} was refused with {Code};", worker)
        self.assertIn(
            "No payment channel named '{channel}' is configured.",
            source("Payments.Application", "Provider", "UnknownPaymentChannelException.cs"))

    def test_the_first_step_needs_the_line_and_the_exception_that_names_the_channel(self):
        line = "Reconciling the payment for order x on channel gameday failed; the row backs off."
        stack = World(lines=[line], named=[line])
        self.assertTrue(faults.first_step(stack.world)[0])
        self.assertEqual(harness.regex_literal(faults.CAUSE_MESSAGE), stack.searches[1][2])
        self.assertFalse(faults.first_step(World(lines=[line]).world)[0])
        self.assertFalse(faults.first_step(World().world)[0])

    def test_the_settle_outlasts_the_rules_window_and_the_deadline_its_for(self):
        self.assertIn("[20m]", rule(faults.ALERT))
        self.assertEqual(20 * 60, faults.SETTLE.signal_seconds)
        held = re.search(r"for: (\d+)m", rule(faults.ALERT))
        self.assertEqual(int(held.group(1)) * 60, faults.DEADLINE.for_seconds)


class Refused(unittest.TestCase):
    def test_it_opens_the_series_before_it_sends_what_the_rule_counts(self):
        stack = World()
        refused.cause(stack.world)
        self.assertEqual([("unsigned", "default")] * (refused.REFUSALS + 1), stack.sent)
        self.assertEqual([refused.SERIES], stack.queries)

    def test_it_sends_more_than_the_rules_floor(self):
        floor = int(re.search(r"\) > (\d+)\n", rule(refused.ALERT)).group(1))
        self.assertGreater(refused.REFUSALS, floor)

    def test_a_series_that_never_appears_is_a_timeout_and_nothing_more_is_sent(self):
        stack = World(series=False)
        with mock.patch.object(refused, "SERIES_SECONDS", 0), self.assertRaises(harness.Timeout):
            refused.cause(stack.world)
        self.assertEqual([("unsigned", "default")], stack.sent)

    def test_an_answer_that_is_not_a_refusal_is_an_error(self):
        with self.assertRaises(harness.GameDayError):
            refused.cause(World(status=204).world)

    def test_the_query_is_the_runbooks_and_the_channel_is_composes(self):
        self.assertIn(squash(refused.FIRST_QUERY), squash(runbook(refused.RUNBOOK)))
        compose = (harness.ROOT / "deploy/compose/services/payments.yml").read_text(encoding="utf-8")
        self.assertIn(f"Payments__Channels__{refused.CHANNEL}__NotificationSecret", compose)

    def test_the_first_step_needs_more_refused_than_taken(self):
        def rows(refused_count, taken):
            return [
                {"metric": {"channel": "default", "outcome": "refused"}, "value": [0, str(refused_count)]},
                {"metric": {"channel": "default", "outcome": "taken"}, "value": [0, str(taken)]},
                {"metric": {"channel": "other", "outcome": "refused"}, "value": [0, "99"]}]
        self.assertTrue(refused.first_step(World(rows=rows(10, 2)).world)[0])
        self.assertFalse(refused.first_step(World(rows=rows(2, 10)).world)[0])
        self.assertFalse(refused.first_step(World().world)[0])

    def test_restore_touches_nothing(self):
        stack = World()
        refused.restore(stack.world)
        self.assertEqual([], stack.sent)


class TheIngress(unittest.TestCase):
    def test_an_unsigned_delivery_is_a_post_to_the_channels_path_with_no_signature(self):
        seen = []

        def send(method, url, headers, body):
            seen.append((method, url, headers, body))
            return 401, ""

        self.assertEqual(401, harness.Ingress(send, "http://payments:8080/").unsigned("default"))
        method, url, headers, _ = seen[0]
        self.assertEqual(("POST", "http://payments:8080/v1/payments/notifications/default"), (method, url))
        self.assertFalse({name for name in headers if name.lower().startswith("x-signature")})

    def test_the_path_and_the_headers_it_leaves_out_are_the_hosts(self):
        self.assertIn(
            '"/v1/payments/notifications/{channel}"',
            source("Payments.Api", "Endpoints", "NotificationEndpoints.cs"))
        signature = source("Payments.Infrastructure", "Provider", "NotificationSignature.cs")
        self.assertIn('TimestampHeader = "X-Signature-Timestamp"', signature)
        self.assertIn('SignatureHeader = "X-Signature"', signature)

    def test_its_address_is_the_simulators_and_composes(self):
        self.assertIn(
            'LocalPayments = "http://localhost:5104/"',
            (harness.ROOT / "tools/psp-simulator/SimulatorCommand.cs").read_text(encoding="utf-8"))
        self.assertEqual("http://localhost:5104", harness.PAYMENTS)
        self.assertIn(
            '"127.0.0.1:5104:8080"',
            (harness.ROOT / "deploy/compose/services/payments.yml").read_text(encoding="utf-8"))


class TheOneWithNoScript(unittest.TestCase):
    def test_its_reason_is_the_simulators_and_the_mappings_still_bear_it_out(self):
        reason = coverage.NOT_ON_COMPOSE["payment-notifications-missing.md"]
        self.assertIn("keeps no state", reason)
        mappings = harness.ROOT / "deploy" / "compose" / "psp-simulator" / "mappings"
        pending_starts = [path.name for path in mappings.glob("start-*.json")
                          if "action_required" in path.read_text(encoding="utf-8")]
        self.assertEqual(["start-display.json", "start-redirect.json"], sorted(pending_starts))
        # Each start that leaves a payment pending has a read that keeps it pending, so no check settles one.
        for name, prefix in (("get-pending-display.json", "psp_04_"), ("get-pending.json", "psp_03_")):
            text = (mappings / name).read_text(encoding="utf-8")
            self.assertIn(f"/v2/payments/{prefix}*", text)
            self.assertIn('\\"status\\":\\"pending\\"', text)


if __name__ == "__main__":
    unittest.main()
