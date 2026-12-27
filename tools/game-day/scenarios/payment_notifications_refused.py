"""docs/runbooks/payment-notifications-refused.md. Alert: PaymentNotificationsRefused, no `for:`.
Cause:      unsigned deliveries to the default channel's ingress: one to open the series, then enough to pass the floor.
First step: the runbook's first query as written, which must count the channel's refusals above what it took.
Restore:    nothing to take back: a refusal changes no row, and the count leaves the rule's 30m window on its own.
"""

from __future__ import annotations

import harness

RUNBOOK = "payment-notifications-refused.md"
IMPACT = "none"
ALERT = "PaymentNotificationsRefused"
# The count is past its floor when the cause returns, so the export and the evaluation are the whole wait.
DEADLINE = harness.Deadline(signal_seconds=0)
# `increase(...[30m])` holds the refusals until the last leaves the window.
SETTLE = harness.Deadline(signal_seconds=30 * 60)
CHANNEL = "default"
# Twice the rule's floor, which test_payments.py reads from the rule.
REFUSALS = 10
# One export and one scrape of slack for the opening refusal to become a series.
SERIES_SECONDS = 2 * harness.EXPORT_INTERVAL_SECONDS
BLOCKING_SECONDS = SERIES_SECONDS
SERIES = f'payments_notifications_total{{outcome="refused", channel="{CHANNEL}"}}'

# The runbook's first query, verbatim apart from its layout.
FIRST_QUERY = "sum by (channel, outcome) (increase(payments_notifications_total[30m]))"


def _refuse(world: harness.World, count: int) -> None:
    for _ in range(count):
        status = world.ingress.unsigned(CHANNEL)
        if status != 401:
            raise harness.GameDayError(f"an unsigned delivery to `{CHANNEL}` was answered {status}, not 401")


def cause(world: harness.World) -> None:
    _refuse(world, 1)
    # `increase` reads a series' first sample as nothing, so the refusals the rule counts wait for the series.
    harness.wait_until(
        lambda: (bool(world.alerts.query(SERIES)), "no refused series for the channel yet"),
        SERIES_SECONDS,
        "the opening refusal reaching Prometheus")
    _refuse(world, REFUSALS)
    world.say(f"sent {REFUSALS + 1} unsigned deliveries to the `{CHANNEL}` channel's ingress")


def first_step(world: harness.World) -> tuple[bool, str]:
    counts = {row["metric"].get("outcome"): float(row["value"][1])
              for row in world.alerts.query(FIRST_QUERY) if row["metric"].get("channel") == CHANNEL}
    refused, taken = counts.get("refused", 0.0), counts.get("taken", 0.0)
    if refused <= taken:
        return False, f"the query counts {refused:.0f} refused against {taken:.0f} taken on `{CHANNEL}`"
    return True, f"{refused:.0f} refused against {taken:.0f} taken on `{CHANNEL}` in the window"


def restore(world: harness.World) -> None:
    """Nothing: the cause wrote no row and stopped nothing, so there is no state for a restore to find."""


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
