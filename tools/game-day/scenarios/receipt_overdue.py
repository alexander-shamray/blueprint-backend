"""docs/runbooks/receipt-overdue.md. Alert: ReceiptOverdue, no `for:`.
Cause:      Forced through SQL: a refund's receipt due 13 hours ago behind a failed sale's; the organic route is 12h.
First step: the runbook's query as written, which must list the planted refund and its sale's state.
Restore:    delete both receipts and their order by its id and nothing wider, then wait for the alert to resolve.
"""

from __future__ import annotations

import harness

RUNBOOK = "receipt-overdue.md"
IMPACT = "none"
ALERT = "ReceiptOverdue"
FORCED_THROUGH_SQL = True
# A count of rows already past their age, which ReceiptStats reads afresh at each export.
DEADLINE = harness.Deadline(signal_seconds=0)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000b1"
SALE_ID = "6a3e0000-0000-4000-8000-0000000000b2"
REFUND_RECEIPT_ID = "6a3e0000-0000-4000-8000-0000000000b3"
DATABASE = "Receipts"
# Past FiscalOptions.OverdueAge, which test_receipts.py reads from the source.
AGE_HOURS = 13

# ReceiptClaims takes a refund's receipt only behind an Issued sale's, so the worker leaves this one where it is.
_PLANT = f"""
INSERT INTO receipts.Orders (OrderId) VALUES ('{ORDER_ID}');
INSERT INTO receipts.Receipts
    (ReceiptId, OrderId, Kind, RefundId, Amount, Currency, State, DueAt, EndedAt, Attempts)
VALUES
    ('{SALE_ID}', '{ORDER_ID}', N'Sale', NULL, 42.10, N'EUR', N'Abandoned',
     DATEADD(hour, -{AGE_HOURS}, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET(), 9),
    ('{REFUND_RECEIPT_ID}', '{ORDER_ID}', N'Refund', '{REFUND_RECEIPT_ID}', 42.10, N'EUR', N'Pending',
     DATEADD(hour, -{AGE_HOURS}, SYSDATETIMEOFFSET()), NULL, 0);
"""

# The runbook's query, verbatim apart from its layout.
_OVERDUE = """
SELECT
    r.ReceiptId,
    r.OrderId,
    r.Kind,
    r.DueAt,
    r.FirstAskedAt,
    r.Attempts,
    r.NextAttemptAt,
    r.FiscalChannel,
    SaleState = s.State
FROM receipts.Receipts r
LEFT JOIN receipts.Receipts s
    ON s.OrderId = r.OrderId
    AND s.Kind = N'Sale'
WHERE r.State = N'Pending'
    AND r.DueAt < DATEADD(hour, -12, SYSDATETIMEOFFSET())
ORDER BY r.DueAt;
"""

_REMOVE = f"""
DELETE FROM receipts.Receipts WHERE OrderId = '{ORDER_ID}';
DELETE FROM receipts.Orders WHERE OrderId = '{ORDER_ID}';
"""


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted a refund's receipt for order {ORDER_ID}, due {AGE_HOURS} hours ago behind a failed sale's")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_OVERDUE, DATABASE).splitlines()
            if REFUND_RECEIPT_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the overdue receipt"
    if "|Refund|" not in rows[0] or not rows[0].rstrip().endswith("|Abandoned"):
        return False, f"the planted receipt's row does not show a refund behind a failed sale: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
