"""docs/runbooks/stuck-saga.md. Alert: StuckProcess, no `for:`.
Cause:      Forced through SQL: an instance two hours in AwaitingStock; the organic route is a lost timer and 65 min.
First step: the runbook's query as written, which must list the planted instance in its state.
Restore:    delete that instance by its CorrelationId and nothing wider, then wait for the alert to resolve.
"""

from __future__ import annotations

import harness

RUNBOOK = "stuck-saga.md"
IMPACT = "none"
ALERT = "StuckProcess"
FORCED_THROUGH_SQL = True
# Planted past its limit, and FulfilmentProcessStats reads the table afresh at each export.
DEADLINE = harness.Deadline(signal_seconds=0)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000d7"
DATABASE = "Ordering"
STATE = "AwaitingStock"
# Past the state's limit, which test_stuck_saga.py reads from the source.
AGE_MINUTES = 120

# No order and no schedule stand behind the row, so nothing moves it and nothing is sent for it.
_PLANT = f"""
INSERT INTO ordering.OrderFulfilmentStates
    (CorrelationId, CurrentState, OrderId, Total, Currency, StartedAt, StateEnteredAt)
VALUES
    ('{ORDER_ID}', '{STATE}', '{ORDER_ID}', 1.00, 'EUR', DATEADD(minute, -{AGE_MINUTES}, SYSDATETIMEOFFSET()),
     DATEADD(minute, -{AGE_MINUTES}, SYSDATETIMEOFFSET()));
"""

# The runbook's query, verbatim apart from its layout.
_STUCK = """
SELECT
    OrderId        = s.CorrelationId,
    s.CurrentState,
    s.StartedAt,
    s.StateEnteredAt,
    OverdueMinutes = DATEDIFF(minute, COALESCE(s.StateEnteredAt, s.StartedAt), SYSDATETIMEOFFSET()) - l.Minutes,
    s.CancelReason,
    s.PaymentVerdictOutstanding,
    s.StockReleaseSettled,
    s.CancellationObserved
FROM ordering.OrderFulfilmentStates s
INNER JOIN (
    VALUES
        ('AwaitingStock', 65),
        ('AwaitingPayment', 120),
        ('EndingPayment', 75),
        ('AwaitingPrice', 135),
        ('AwaitingConfirmation', 70),
        ('Confirmed', 4380),
        ('Compensating', 75)
) l (State, Minutes)
    ON l.State = s.CurrentState
WHERE DATEDIFF(minute, COALESCE(s.StateEnteredAt, s.StartedAt), SYSDATETIMEOFFSET()) >= l.Minutes
ORDER BY OverdueMinutes DESC;
"""

_REMOVE = f"DELETE FROM ordering.OrderFulfilmentStates WHERE CorrelationId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted saga instance {ORDER_ID}, {AGE_MINUTES} minutes in {STATE} with no timer behind it")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_STUCK, DATABASE).splitlines() if ORDER_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the stuck instance"
    if f"|{STATE}|" not in rows[0]:
        return False, f"the planted instance's row does not show it in {STATE}: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
