"""The stuck-saga scenario against the runbook, the rule and the sources it quotes. No Docker.

    cd tools/game-day && py -3.12 -m unittest test_stuck_saga
"""

import re
import unittest

import harness
from scenarios import stuck_saga as module

ORDERING = harness.ROOT / "src" / "Services" / "Ordering" / "Ordering.Infrastructure"
UNIT_MINUTES = {"Minutes": 1, "Hours": 60, "Days": 1440}


def squash(text):
    return re.sub(r"\s+", " ", text).strip()


def minutes(source, name):
    unit, value = re.search(rf"TimeSpan {name} = TimeSpan\.From(\w+)\((\d+)\);", source).groups()
    return int(value) * UNIT_MINUTES[unit]


def limits():
    """Each state's limit in minutes, from the saga's delays, the longest a price is held and the gauge's margin."""
    saga = (ORDERING / "Messaging" / "OrderFulfilmentSaga.cs").read_text(encoding="utf-8")
    stats = (ORDERING / "Observability" / "FulfilmentProcessStats.cs").read_text(encoding="utf-8")
    rules = (ORDERING.parent / "Ordering.Domain" / "Orders" / "PriceHoldRules.cs").read_text(encoding="utf-8")
    held = int(re.search(r"PriceHoldRules Off .*FromMinutes\((\d+)\)\);", rules, re.DOTALL).group(1))
    margin = minutes(stats, "Margin")
    return {
        "AwaitingStock": minutes(saga, "StockTimeoutDelay") + margin,
        "AwaitingPayment": max(minutes(saga, "PaymentTimeoutDelay"), held) + margin,
        "EndingPayment": minutes(saga, "PaymentEndTimeoutDelay") + margin,
        "AwaitingPrice": held + minutes(saga, "PaymentTimeoutDelay") + margin,
        "AwaitingConfirmation": minutes(saga, "ConfirmationTimeoutDelay") + margin,
        "Confirmed": minutes(saga, "DespatchTimeoutDelay") + margin,
        "Compensating": max(minutes(saga, "ReleaseTimeoutDelay"), minutes(saga, "PaymentTimeoutDelay")) + margin,
    }


class Stack:
    """A stack that answers one query, and records what is sent to it."""

    def __init__(self, sql=""):
        self.sent = []
        outer = self

        class Compose:
            def exec_sql(self, statement, database):
                outer.sent.append((database, statement))
                return sql

        self.world = harness.World(Compose(), None, None, None, lambda line: None)


class StuckSaga(unittest.TestCase):
    def test_the_query_is_the_runbooks_and_its_minutes_are_the_gauges_limits(self):
        text = (harness.ROOT / "docs" / "runbooks" / module.RUNBOOK).read_text(encoding="utf-8")
        self.assertIn(squash(module._STUCK), squash(text))
        listed = {state: int(value) for state, value in re.findall(r"\('(\w+)', (\d+)\)", module._STUCK)}
        self.assertEqual(limits(), listed)

    def test_the_plant_is_past_its_states_limit_and_names_columns_the_table_has(self):
        self.assertGreater(module.AGE_MINUTES, limits()[module.STATE])
        self.assertEqual(2, module._PLANT.count(f"DATEADD(minute, -{module.AGE_MINUTES}, SYSDATETIMEOFFSET())"))
        snapshot = ORDERING / "Persistence" / "Migrations" / "OrderingDbContextModelSnapshot.cs"
        entity = snapshot.read_text(encoding="utf-8").split("OrderFulfilmentState\"", 1)[1].split("b.HasKey", 1)[0]
        mapped = set(re.findall(r'b\.Property<[^>]+>\("(\w+)"\)', entity))
        columns = re.search(r"\(([\w, ]+)\)\s+VALUES", module._PLANT).group(1)
        self.assertLessEqual({column.strip() for column in columns.split(",")}, mapped)

    def test_the_restore_deletes_the_planted_instance_and_nothing_wider(self):
        stack = Stack()
        module.cause(stack.world)
        module.restore(stack.world)
        self.assertEqual(["Ordering", "Ordering"], [database for database, _ in stack.sent])
        self.assertEqual(
            f"DELETE FROM ordering.OrderFulfilmentStates WHERE CorrelationId = '{module.ORDER_ID}';",
            stack.sent[1][1])

    def test_the_first_step_needs_the_planted_instance_in_its_state(self):
        row = f"{module.ORDER_ID.upper()}|AwaitingStock|2026-12-09|2026-12-09|55|NULL|0|0|0"
        self.assertTrue(module.first_step(Stack(row).world)[0])
        self.assertFalse(module.first_step(Stack(row.replace("AwaitingStock", "Confirmed")).world)[0])
        self.assertFalse(module.first_step(Stack("").world)[0])

    def test_the_rule_reads_the_gauge_every_service_shares_and_names_no_service(self):
        rules = (harness.ROOT / "deploy" / "observability" / "alerts" / "platform-alerts.yaml").read_text(
            encoding="utf-8")
        rule = rules.split(f"alert: {module.ALERT}\n", 1)[1].split("- alert:", 1)[0]
        self.assertIn("expr: max by (service_name, process, state) (business_process_overdue_seconds) > 0", rule)


if __name__ == "__main__":
    unittest.main()
