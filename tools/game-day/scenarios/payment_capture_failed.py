"""docs/runbooks/payment-capture-failed.md. Alert: PaymentNotCaptured, no `for:`.
Cause:      an authorised payment planted through SQL, then a CapturePayment for it, which the simulator declines.
First step: the runbook's query as written, which must list the planted payment as refused with capture_expired.
Restore:    delete that payment and the review Ordering raised for it, by their OrderId, then wait out the 30m window.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-capture-failed.md"
IMPACT = "none"
ALERT = "PaymentNotCaptured"
# One delivery; one count is the condition, by the rule's branch for a new series.
DEADLINE = harness.Deadline(signal_seconds=30)
# `increase(...[30m])`, and the new-series branch beside it, hold the count for the window.
SETTLE = harness.Deadline(signal_seconds=30 * 60)
ENDPOINT = "payments-commands"
MESSAGE_TYPE = "urn:message:Common.Contracts.Payments.V1:CapturePayment"
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a5"
DATABASE = "Payments"
REASON = "capture_expired"

# A reference the simulator's capture-declined mapping refuses. No check is owed, so the reconciliation loop leaves it.
_PLANT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
VALUES
    ('{ORDER_ID}', N'Authorised', 42.10, 'EUR', 'default', N'psp_07_gameday', SYSDATETIMEOFFSET());
"""

# The runbook's query, verbatim apart from its layout.
_REFUSED = """
SELECT
    i.OrderId,
    i.Status,
    i.Channel,
    i.Reference,
    i.Amount,
    i.Currency,
    i.CaptureFailedAt,
    i.CaptureFailureReason
FROM payments.PaymentIntents i
WHERE i.CaptureFailedAt > DATEADD(day, -1, SYSDATETIMEOFFSET())
ORDER BY i.CaptureFailedAt;
"""

_REMOVE = f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';"
_REMOVE_REVIEW = f"DELETE FROM ordering.OrderReviews WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.broker.open()
    try:
        sent = world.broker.publish(
            ENDPOINT, MESSAGE_TYPE, {"orderId": ORDER_ID, "amount": 42.10, "currency": "EUR"})
    finally:
        world.broker.close()
    world.say(f"planted Authorised payment {ORDER_ID} and asked for its capture, which its provider declines: {sent}")


def first_step(world: harness.World) -> tuple[bool, str]:
    rows = [line for line in world.compose.exec_sql(_REFUSED, DATABASE).splitlines() if ORDER_ID in line.lower()]
    if not rows:
        return False, "the runbook's query did not list the planted payment"
    if "|Authorised|" not in rows[0] or not rows[0].rstrip().endswith(f"|{REASON}"):
        return False, f"the planted payment's row does not show a capture refused with {REASON}: {rows[0][:200]}"
    return True, rows[0][:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)
    world.compose.exec_sql(_REMOVE_REVIEW)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
