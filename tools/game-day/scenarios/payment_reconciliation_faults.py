"""docs/runbooks/payment-reconciliation-faults.md (the dropped-channel row). Alert: PaymentReconciliationFaulting.
Cause:      Forced through SQL: a Pending intent on a channel no host configures; the organic route is a release.
First step: the runbook's Loki read as written; its exception must say that no such channel is configured.
Restore:    delete that intent by its OrderId and nothing wider, then wait out the rule's 20m window.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-reconciliation-faults.md"
IMPACT = "none"
ALERT = "PaymentReconciliationFaulting"
FORCED_THROUGH_SQL = True
# ReconciliationOptions.Tick to claim the row, then Interval to its second fault, the first `increase` can read.
DEADLINE = harness.Deadline(signal_seconds=15 + 60 + 15, for_seconds=25 * 60)
# `increase(...[20m])` holds the last fault until it leaves the window, and the channel has no answer to outnumber it.
SETTLE = harness.Deadline(signal_seconds=20 * 60)
ORDER_ID = "6a3e0000-0000-4000-8000-0000000000a3"
DATABASE = "Payments"
CHANNEL = "gameday"
LOG_SERVICE = "Payments.Worker"
# The runbook's pattern: ReconciliationWorker's CheckFailed and CheckRefused lines.
CHECK_FAULTED = "Reconciling the payment for order .* (failed|was refused)"
# UnknownPaymentChannelException's own wording, which the hosts log as metadata and not in the line.
CAUSE_MESSAGE = f"No payment channel named '{CHANNEL}' is configured."

# Older than ReconciliationOptions.PendingAge, so the claim takes it at once and backs it off after each fault.
_PLANT = f"""
INSERT INTO payments.PaymentIntents
    (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, NextCheckAt)
VALUES
    ('{ORDER_ID}', N'Pending', 42.10, 'EUR', '{CHANNEL}', N'psp_gameday_fault',
     DATEADD(minute, -10, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
"""

_REMOVE = f"DELETE FROM payments.PaymentIntents WHERE OrderId = '{ORDER_ID}';"


def cause(world: harness.World) -> None:
    world.compose.exec_sql(_PLANT, DATABASE)
    world.say(f"planted Pending payment {ORDER_ID} on the channel `{CHANNEL}`, which the worker does not hold")


def first_step(world: harness.World) -> tuple[bool, str]:
    since = world.since_cause()
    faulted = world.logs.search(LOG_SERVICE, CHECK_FAULTED, since)
    if not faulted:
        return False, "Loki has no `Reconciling the payment for order … failed` line from the worker"
    named = world.logs.search(LOG_SERVICE, CHECK_FAULTED, since, exception=harness.regex_literal(CAUSE_MESSAGE))
    if not named:
        return False, f"no faulted check's exception says `{CAUSE_MESSAGE}`; the first line says: " \
                      f"{faulted[0].strip()[:200]}"
    return True, named[0].strip()[:200] + f" with exception `{CAUSE_MESSAGE}`"


def restore(world: harness.World) -> None:
    world.compose.exec_sql(_REMOVE, DATABASE)


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
