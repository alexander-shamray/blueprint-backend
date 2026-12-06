"""docs/runbooks/payment-review.md. Alert: PaymentNeedsAPerson, no `for:`.
Cause:      Forced through SQL: an intent of 1.00 EUR the simulator reads as 42.10 authorised; no organic route here.
First step: the runbook's Loki read as written, which must return the worker's error line naming the planted order.
Restore:    delete that intent by its OrderId and nothing wider, then wait out the rule's 30m window.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-review.md"
IMPACT = "none"
ALERT = "PaymentNeedsAPerson"
FORCED_THROUGH_SQL = True
# ReconciliationOptions.Tick to claim the row; one count is the condition, by the rule's branch for a new series.
DEADLINE = harness.Deadline(signal_seconds=15 + 15)
# `increase(...[30m])`, and the new-series branch beside it, hold the count for the window.
SETTLE = harness.Deadline(signal_seconds=30 * 60)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a2"
DATABASE = "Payments"
LOG_SERVICE = "Payments.Worker"
# The runbook's pattern: ApplyProviderStatusHandler's NotApplied line and ReconciliationWorker's NeedsAPerson.
NOT_APPLIED = "which was not applied|found money a person must look at|was not returned in full"

# Older than ReconciliationOptions.PendingAge, so the claim takes it at once. The simulator's get mapping answers
# any other reference as an authorised payment of 42.10 EUR, which is not this intent's money: a mismatch.
_PLANT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, NextCheckAt)
VALUES
    ('{ORDER_ID}', N'Pending', 1.00, 'EUR', 'default', N'psp_gameday_review',
     DATEADD(minute, -10, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
"""

_REMOVE = f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted Pending payment {ORDER_ID} of 1.00 EUR, which its provider holds as 42.10 authorised")


def first_step(world: harness.World) -> tuple[bool, str]:
    lines = world.logs.search(LOG_SERVICE, NOT_APPLIED, world.since_cause())
    if not lines:
        return False, "Loki has no `… which was not applied` line from the worker"
    named = [line for line in lines if ORDER_ID in line.lower()]
    if not named:
        return False, f"no such line names the planted order; the first says: {lines[0].strip()[:200]}"
    return True, named[0].strip()[:200]


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
