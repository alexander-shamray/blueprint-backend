"""docs/runbooks/price-copy-late.md. Alert: PriceCopyLate, no `for:`.
Cause:      two made-up products priced through SQL, then a PriceChanged for each held on a paused ordering-api.
First step: the runbook's count by bound, which must show two changes past 120 seconds, and its read of the queue.
Restore:    unpause ordering-api, let it empty its queue, delete the two prices, then wait out the 30m window.
"""

from __future__ import annotations

import time
import uuid

import harness

RUNBOOK = "price-copy-late.md"
IMPACT = "outage"
ALERT = "PriceCopyLate"
CONSUMER = "ordering-api"
ENDPOINT = "ordering-catalog-events"
MESSAGE_TYPE = "urn:message:Common.Contracts.Catalog.V1:PriceChanged"
# No product in Catalog has these, so no order and no real price meets the run.
PRODUCTS = ("6a3e0000-0000-4000-8000-0000000000c1", "6a3e0000-0000-4000-8000-0000000000c2")
THRESHOLD_SECONDS = 120
# Past the threshold with room for the seconds between the publishes and the pause's end.
HOLD_SECONDS = THRESHOLD_SECONDS + 30
# The bound on the unpaused consumer reconnecting and reading what waited.
DRAIN_SECONDS = 120
DEADLINE = harness.Deadline(signal_seconds=30)
# `increase(...[30m])`, and the new-series branch beside it, hold the changes for the window.
SETTLE = harness.Deadline(signal_seconds=30 * 60)
BLOCKING_SECONDS = HOLD_SECONDS + DRAIN_SECONDS

# The runbook's queries, verbatim apart from their layout.
BY_BOUND = 'sum by (le) (last_over_time(pricing_copy_lag_seconds_bucket{service_name="Ordering.Api"}[30m]))'
WAITING = 'sum by (queue) (rabbitmq_queue_messages{queue=~"ordering-catalog-events(_error)?"})'


def _plant(product: str) -> str:
    # An existing row, since a first price is not a change; its old stamp lets the event through the order guard.
    return f"""
INSERT INTO ordering.ProductPrices
    (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
VALUES
    ('{product}', 'EUR', 10.00, 1, '2026-01-01T00:00:00+00:00');
"""


def cause(world: harness.World) -> None:
    for product in PRODUCTS:
        world.compose.exec_sql(_plant(product))
    world.broker.open()
    try:
        # A pause and not a stop, for queue_backlog.py's reason: a restarted process exports a new series.
        world.compose.pause(CONSUMER)
        for product in PRODUCTS:
            world.broker.publish(
                ENDPOINT,
                MESSAGE_TYPE,
                {
                    "messageId": str(uuid.uuid4()),
                    "correlationId": product,
                    "occurredAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
                    "productId": product,
                    "amount": 12.00,
                    "currency": "EUR"})
    finally:
        world.broker.close()
    time.sleep(HOLD_SECONDS)
    world.compose.unpause(CONSUMER)
    world.say(f"two changed prices waited {HOLD_SECONDS}s for a paused {CONSUMER}")


def first_step(world: harness.World) -> tuple[bool, str]:
    counts = {float(row["metric"]["le"]): float(row["value"][1]) for row in world.alerts.query(BY_BOUND)}
    if float("inf") not in counts or THRESHOLD_SECONDS not in counts:
        return False, f"the runbook's count by bound has no {THRESHOLD_SECONDS} or no +Inf: {sorted(counts)}"
    late = counts[float("inf")] - counts[THRESHOLD_SECONDS]
    if late < len(PRODUCTS):
        return False, f"the runbook's count shows {late:.0f} late changes, and the cause made {len(PRODUCTS)}"
    waiting = {row["metric"].get("queue"): float(row["value"][1]) for row in world.alerts.query(WAITING)}
    if ENDPOINT not in waiting:
        return False, f"the runbook's queue query does not read {ENDPOINT}: {sorted(map(str, waiting))}"
    return True, f"{late:.0f} changes past {THRESHOLD_SECONDS}s, and {ENDPOINT} holds {waiting[ENDPOINT]:.0f}"


def _drained(world: harness.World) -> tuple[bool, str]:
    depth = world.broker.queues().get(ENDPOINT, (0, 0))[0]
    return depth == 0, f"{ENDPOINT} holds {depth}"


def restore(world: harness.World) -> None:
    world.compose.unpause(CONSUMER)
    world.broker.close()
    # Before the delete: a change read after it would write the row again, as a first price.
    harness.wait_until(lambda: _drained(world), DRAIN_SECONDS, f"{CONSUMER} reading what waited for it")
    for product in PRODUCTS:
        world.compose.exec_sql(f"DELETE FROM ordering.ProductPrices WHERE ProductId = '{product}';")


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
