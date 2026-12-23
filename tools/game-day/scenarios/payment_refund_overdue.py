"""docs/runbooks/payment-refund-overdue.md. Alert: PaymentRefundOverdue, no `for:`.
Cause:      Forced through SQL: a captured payment's refund, accepted six days ago; the organic route is 5 days.
First step: the runbook's query as written, which must list the planted refund and its payment as captured.
Restore:    delete that refund by its RefundId and that payment by its OrderId, then wait for the alert to resolve.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-refund-overdue.md"
IMPACT = "none"
ALERT = "PaymentRefundOverdue"
FORCED_THROUGH_SQL = True
# A count of rows already past their age, which OverdueStats reads afresh at each export.
DEADLINE = harness.Deadline(signal_seconds=0)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a4"
REFUND_ID = "6a3e0000-0000-4000-8000-0000000000b4"
DATABASE = "Payments"
# Past ReconciliationOptions.RefundOverdueAge, which test_payments.py reads from the source.
AGE_DAYS = 6

# A reference the simulator's get-captured mapping reads as captured with no refund, so the check it is due finds the
# refund unsettled every time, as a provider that never settles one reads.
_PLANT_PAYMENT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CapturedAmount, CreatedAt, NextCheckAt)
VALUES
    ('{ORDER_ID}', N'Captured', 42.10, 'EUR', 'default', N'psp_06_gameday', 42.10,
     DATEADD(day, -{AGE_DAYS}, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
"""

_PLANT_REFUND = f"""
INSERT INTO payments.Refunds
    (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt)
VALUES
    ('{REFUND_ID}', '{ORDER_ID}', 'Refund', 'Accepted', N'gameday', N'psp_06_gameday', 10.00, 'EUR',
     DATEADD(day, -{AGE_DAYS}, SYSDATETIMEOFFSET()));
"""

# The runbook's query, verbatim apart from its layout.
_OVERDUE = """
SELECT
    r.RefundId,
    r.OrderId,
    r.Amount,
    r.Currency,
    r.Reason,
    RequestedAt = r.VoidedAt,
    i.Channel,
    r.Reference,
    PaymentStatus = i.Status,
    i.NextCheckAt,
    i.CheckAttempts
FROM payments.Refunds r
LEFT JOIN payments.PaymentIntents i
    ON i.OrderId = r.OrderId
    AND i.Sequence = r.Sequence
WHERE r.Status = 'Accepted'
    AND r.VoidedAt < DATEADD(day, -5, SYSDATETIMEOFFSET())
ORDER BY r.VoidedAt;
"""

_REMOVE = f"""
DELETE FROM payments.Refunds WHERE RefundId = '{REFUND_ID}';
DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';
"""


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT_PAYMENT, DATABASE)
    world.compose.exec_sql(_PLANT_REFUND, DATABASE)
    world.say(f"planted refund {REFUND_ID}, accepted {AGE_DAYS} days ago, which its provider never shows settled")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_OVERDUE, DATABASE).splitlines() if REFUND_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the overdue refund"
    if "|Captured|" not in rows[0]:
        return False, f"the planted refund's row does not show its payment as captured: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
