"""docs/runbooks/payment-collection-overdue.md. Alert: PaymentCollectionOverdue, no `for:`.
Cause:      Forced through SQL: a payment due on delivery, opened fifteen days ago; the organic route is 14 days.
First step: the runbook's query as written, which must list the planted payment.
Restore:    delete that payment by its OrderId and nothing wider, then wait for the alert to resolve.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-collection-overdue.md"
IMPACT = "none"
ALERT = "PaymentCollectionOverdue"
FORCED_THROUGH_SQL = True
# A count of rows already past their age, which OverdueStats reads afresh at each export.
DEADLINE = harness.Deadline(signal_seconds=0)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a6"
DATABASE = "Payments"
# Past ReconciliationOptions.CollectionOverdueAge, which test_payments.py reads from the source.
AGE_DAYS = 15

# The reference is the order's id, as OnDeliveryProvider answers, and no check is owed, so nothing else touches it.
_PLANT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
VALUES
    ('{ORDER_ID}', N'OnDelivery', 42.10, 'EUR', 'default', N'{ORDER_ID}',
     DATEADD(day, -{AGE_DAYS}, SYSDATETIMEOFFSET()));
"""

# The runbook's query, verbatim apart from its layout.
_OVERDUE = """
SELECT
    i.OrderId,
    i.Sequence,
    i.Channel,
    i.Amount,
    i.Currency,
    OpenedAt = i.CreatedAt
FROM payments.PaymentIntents i
LEFT JOIN payments.PaymentOrders o
    ON o.OrderId = i.OrderId
WHERE i.Status = 'OnDelivery'
    AND i.CaptureFailedAt IS NULL
    AND o.CancelledAt IS NULL
    AND NOT EXISTS (
        SELECT 1
        FROM payments.PaymentSupplements s
        WHERE s.OrderId = i.OrderId
            AND s.Sequence = i.Sequence
            AND s.ClosedAt IS NOT NULL)
    AND i.CreatedAt < DATEADD(day, -14, SYSDATETIMEOFFSET())
ORDER BY i.CreatedAt;
"""

_REMOVE = f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted payment {ORDER_ID}, opened {AGE_DAYS} days ago, which no channel reports on")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_OVERDUE, DATABASE).splitlines() if ORDER_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the overdue payment"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
