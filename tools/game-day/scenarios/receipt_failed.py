"""docs/runbooks/receipt-failed.md. Alert: ReceiptFailed, no `for:`.
Cause:      a sale's receipt planted through SQL for a product the simulator refuses, which the worker then asks for.
First step: the runbook's query as written, which must list the planted receipt as refused with the simulator's reason.
Restore:    delete the receipt, its order and the review Ordering raised, by their OrderId, then wait out the window.
"""

from __future__ import annotations

import harness

RUNBOOK = "receipt-failed.md"
IMPACT = "none"
ALERT = "ReceiptFailed"
# One pass of the worker; one count is the condition, by the rule's branch for a new series.
DEADLINE = harness.Deadline(signal_seconds=30)
# `increase(...[60m])`, and the new-series branch beside it, hold the count for the window.
SETTLE = harness.Deadline(signal_seconds=60 * 60)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000b4"
RECEIPT_ID = "6a3e0000-0000-4000-8000-0000000000b5"
DATABASE = "Receipts"
PRODUCT = "SIM-REFUSED game day"
REASON = "unknown-tax-category"

# The order first, so a pass that claims the receipt finds the content it states.
_PLANT = f"""
INSERT INTO receipts.Orders
    (OrderId, PackedAt, Currency, TotalAmount, SaleDueAt)
VALUES
    ('{ORDER_ID}', SYSDATETIMEOFFSET(), N'EUR', 42.10, SYSDATETIMEOFFSET());
INSERT INTO receipts.OrderLines
    (OrderId, LineId, ProductId, ProductName, Unit, Quantity, UnitPrice)
VALUES
    ('{ORDER_ID}', '{ORDER_ID}', '{ORDER_ID}', N'{PRODUCT}', N'EA', 1, 42.10);
INSERT INTO receipts.Receipts
    (ReceiptId, OrderId, Kind, Amount, Currency, State, DueAt)
VALUES
    ('{RECEIPT_ID}', '{ORDER_ID}', N'Sale', 42.10, N'EUR', N'Pending', SYSDATETIMEOFFSET());
"""

# The runbook's query, verbatim apart from its layout.
_FAILED = """
SELECT
    r.OrderId,
    r.ReceiptId,
    r.Kind,
    r.State,
    r.RefusalReason,
    r.FiscalChannel,
    r.Amount,
    r.Currency,
    r.EndedAt
FROM receipts.Receipts r
WHERE r.State IN (N'Refused', N'Abandoned')
ORDER BY r.EndedAt DESC;
"""

_REMOVE = f"""
DELETE FROM receipts.Receipts WHERE OrderId = '{ORDER_ID}';
DELETE FROM receipts.Orders WHERE OrderId = '{ORDER_ID}';
"""
_REMOVE_REVIEW = f"DELETE FROM ordering.OrderReviews WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(f"SET XACT_ABORT ON; BEGIN TRANSACTION; {_PLANT} COMMIT;", DATABASE)
    world.say(f"planted a sale's receipt for order {ORDER_ID}, whose product the fiscal channel refuses")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_FAILED, DATABASE).splitlines() if ORDER_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the planted receipt"
    if f"|Refused|{REASON}|" not in rows[0]:
        return False, f"the planted receipt's row does not show a refusal for {REASON}: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)
    world.compose.exec_sql(_REMOVE_REVIEW)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
