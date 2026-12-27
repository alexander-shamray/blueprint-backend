"""docs/runbooks/outbox-broker.md (§9.8's broker-down row). Alert: OutboxBrokerLaneStalled, no `for:`.
Cause:      `stop rabbitmq`, then place an order; its OrderPlaced row waits on the broker lane.
First step: the log read, which the runbook makes in Loki, as the hosts log through OpenTelemetry alone (§13.4).
Restore:    start rabbitmq, then wait for the alert to resolve.
"""

from __future__ import annotations

import harness

RUNBOOK = "outbox-broker.md"
IMPACT = "outage"
ALERT = "OutboxBrokerLaneStalled"
# The age must read above 120s; the rule has no `for:`.
DEADLINE = harness.Deadline(signal_seconds=120)
SERVICE = "ordering-api"
LOG_SERVICE = "Ordering.Api"


def cause(world: harness.World) -> None:
    world.compose.stop("rabbitmq")
    world.say(f"rabbitmq stopped; placed order {world.orders.place()}")


def first_step(world: harness.World) -> tuple[bool, str]:
    claim = world.logs.search(LOG_SERVICE, "Outbox claim failed", world.since_cause())
    message = world.logs.search(
        LOG_SERVICE,
        r"Outbox message .* on lane Broker failed, attempt [0-9]+ of [0-9]+",
        world.since_cause())
    stdout = world.compose.logs(SERVICE, "10m").strip()
    note = "" if stdout else " (the container's stdout is empty, as §13.4 has it, and the runbook reads Loki)"
    if claim:
        return False, f"the log says the dispatcher cannot reach SQL Server: {claim[0].strip()}"
    if message:
        return True, message[0].strip() + note
    # With the broker stopped MassTransit's publish retries inside the call until the dispatcher's
    # deadline (§9.4); its own line comes before MassTransit's, which says nothing of the dispatcher.
    blocked = world.logs.search(LOG_SERVICE, "Outbox publish blocked", world.since_cause())
    if blocked:
        return True, blocked[0].strip() + note
    unreachable = world.logs.search(LOG_SERVICE, "Broker unreachable", world.since_cause())
    if unreachable:
        return True, unreachable[0].strip() + note
    return False, ("neither an `Outbox message … on lane Broker failed` line, an `Outbox publish blocked` one "
                   "nor a `Broker unreachable` one")


def restore(world: harness.World) -> None:
    world.compose.start("rabbitmq")


def settled(world: harness.World) -> tuple[bool, str]:
    state = world.alerts.state(ALERT)
    return state == "inactive", f"{ALERT} is {state}"
