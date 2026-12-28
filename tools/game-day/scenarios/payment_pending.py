"""docs/runbooks/payment-pending.md. Alert: PaymentPendingOverdue, no `for:`.
Cause:      Forced through SQL: a Pending intent three hours old the simulator reads as pending; the organic route is 2h.
First step: the runbook's query as written, which must list the planted payment with no cancellation recorded.
Restore:    delete that intent by its OrderId and nothing wider, then wait out the rule's 30m window.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-pending.md"
IMPACT = "none"
ALERT = "PaymentPendingOverdue"
FORCED_THROUGH_SQL = True
# ReconciliationOptions.Tick to claim the row, then Interval to the second check: `delta` reads a series' first
# sample as nothing, and on a stack that has checked no pending payment the first check is that sample.
DEADLINE = harness.Deadline(signal_seconds=15 + 60 + 15)
# `delta(...[30m])` holds the planted age until its last sample leaves the window.
SETTLE = harness.Deadline(signal_seconds=30 * 60)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a1"
DATABASE = "Payments"
# Past ReconciliationMetrics.Overdue, which test_payments.py reads from the source.
AGE_HOURS = 3

# A reference the simulator's get-pending-display mapping reads as pending for ever, due for its check at once.
_PLANT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, NextCheckAt)
VALUES
    ('{ORDER_ID}', N'Pending', 42.10, 'EUR', 'default', N'psp_04_gameday',
     DATEADD(hour, -{AGE_HOURS}, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
"""

# The runbook's query, verbatim apart from its layout.
_OVERDUE = """
SELECT
    i.OrderId,
    i.Sequence,
    i.Channel,
    i.Reference,
    i.Amount,
    i.Currency,
    i.CreatedAt,
    i.NextCheckAt,
    i.CheckAttempts,
    i.LockedUntil,
    s.ClosedAt,
    o.CancelledAt
FROM payments.PaymentIntents i
LEFT JOIN payments.PaymentOrders o
    ON o.OrderId = i.OrderId
LEFT JOIN payments.PaymentSupplements s
    ON s.OrderId = i.OrderId
    AND s.Sequence = i.Sequence
WHERE i.Status = 'Pending'
    AND i.CreatedAt < DATEADD(hour, -2, SYSDATETIMEOFFSET())
ORDER BY i.CreatedAt;
"""

_REMOVE = f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted Pending payment {ORDER_ID}, {AGE_HOURS} hours old, which its provider reads as pending")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_OVERDUE, DATABASE).splitlines() if ORDER_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the overdue payment"
    # The last column is PaymentOrders.CancelledAt, and no order was recorded for the plant, so it reads NULL.
    if not rows[0].rstrip().upper().endswith("NULL"):
        return False, f"the planted payment's row does not end on a null CancelledAt: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
