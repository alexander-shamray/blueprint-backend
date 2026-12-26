# Runbook — abandoned outbox rows

| | |
|---|---|
| Alert | `OutboxAbandonedRows`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | `max(outbox.abandoned.count)` > 0, per lane |
| Signal | `OutboxMetrics`, in the namespace `Common.Infrastructure.Outbox` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The service team ([§13.8](../backend-architecture/13-observability.md)) |

## Whose service

The alert fires for whichever service exports the gauge, and every example
below is Ordering's. [`outbox-broker.md`](outbox-broker.md#whose-service) says
how to read one for another service.

## What it means

**Permanent data loss.** A message has exceeded §9.4's attempt cap of ten, so
the dispatcher's claim — `WHERE Attempts < @MaxAttempts` — skips it for ever.
Nothing will retry it.

**What it does *not* look like here is a green graph**, and that is worth
knowing before you go looking for one. §13.6 warns that permanent loss can look
identical to a healthy empty backlog; **this platform's gauges are built so it
does not.** `PendingCount` and `OldestAgeSeconds` both count every unprocessed
row, abandoned ones included, so an abandoned row keeps the backlog non-zero and
pins the age gauge — indefinitely.

So the failure mode here is the *other* one: an abandoned row looks exactly like
an ordinary stall on every other panel, and you would work
[`outbox-broker.md`](outbox-broker.md) or
[`projection-lag.md`](projection-lag.md) for ever without fixing it. **That is
what this gauge is for** — it separates a row nothing will retry from one that
is merely waiting.

This is also why the alert has no `for` clause. Every other rule waits out a
transient; an abandoned row is already permanent by the time it is counted, so
waiting only delays the page.

## The lane says whose loss it is

Read the label before anything else, because the blast radius and the recovery
are different:

- **`Broker`** — other services never learned something. The event is gone from
  their world. Whatever they would have done on receipt has not happened, and
  will not, until this row is delivered or the effect is produced another way.
- **`Local`** — this service's own read model is permanently wrong. Users are
  looking at a listing that is missing a row and will stay missing. Ordering's
  `OrderAmendmentProposedDomainEvent` is the exception: its row arms a timer,
  so the proposal stays open and the order unpacked until the customer answers
  or a packer withdraws it
  ([ADR-335](../backend-architecture/adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)).
  So is an `OrderAmendmentAcceptedDomainEvent` with a supplement: its row arms
  that payment's timer and asks Payments for it, so the order waits until a
  packer withdraws the proposal
  ([ADR-379](../backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)).

```promql
max by (service_name, lane) (outbox_abandoned_count)
```

**`max`, never `sum`.** The gauge reads the database, so every replica of the
service exports the same number — Ordering's chart runs three. Summing reports
three times the real count, and the alerts, dashboards and this file all
deduplicate the same way.

## Read the rows before touching them

```sql
SELECT
    Id,
    MessageId,
    CorrelationId,
    TraceParent,
    MessageType,
    Lane,
    Attempts,
    OccurredAt,
    LastError = LEFT(LastError, 2000)
FROM <schema>.OutboxMessages
WHERE ProcessedAt IS NULL
    AND Attempts >= 10
ORDER BY OccurredAt;
```

`LastError` is the first 2000 characters of the exception from the last failure
or hand-back the dispatcher wrote; one naming `BrokerBlockedException` is a
hand-back, which cost the row no attempt. The claim counts each attempt before
delivering it
([ADR-211](../backend-architecture/adr/ADR-211-the-outbox-claim-counts-each-attempt-so-a-row-whose-failure-is-never-written-still-reaches-the-attempt-cap-2073.md)),
so a row whose attempts ended in a replica dying mid-delivery, or in a fail
statement that itself failed, reaches the cap with that text older than its last
attempt, or with none: the service's logs, its `BookkeepingFailed` lines and its
restarts, then say what happened. `TraceParent` ties the row back to the request
that produced it, so the original trace and logs are reachable
([§9.4](../backend-architecture/09-messaging.md)); its second field is the trace
id. `CorrelationId` is never the request's: on a `Broker` row it is the event's
own, and on a `Local` row a value the rows of one command share.

**`LastError` survives a replay**, so reading it is not a race. The dispatcher's
completion statement sets `ProcessedAt` and `LockedUntil` and touches nothing
else, and the replay below clears only `Attempts` and the lease — so the text of
the final failure stays on the row until retention deletes it. An earlier
version of this file warned that a successful redelivery would erase it; that
was wrong about the implementation, and knowing the record persists is what lets
you replay first and diagnose after.

## Deciding: repair, replay, or discard

Work out which of three things happened.

### The message is fine and the world was broken

A broker that refused publishes for longer than the backoff took to exhaust —
ten attempts with `POWER(2, min(n, 8)) * 5` seconds after a failure with `n`
attempts before it is a little over forty minutes to the cap. One that only
blocked them, in an alarm or down behind the bus's own retry, costs a row no
attempt ([§9.4](../backend-architecture/09-messaging.md)). This is the commonest
cause and the easiest: the payload is valid, the destination is now up, and a
replay is correct.

### The message is malformed

A payload the consumer cannot deserialise, or a `MessageType` that no longer
maps. Replaying it will fail ten more times. Fix the mapping or the payload
first — and note that a payload edit is a hand-write into a table, so it wants a
second pair of eyes.

Check the type still resolves; §9.4's `MessageTypeMap` is what turns the column
into a CLR type, and `MessageTypeMapValidator` fails the host at startup on a
duplicate but says nothing about a name that has since been deleted.

### The effect already happened another way

Somebody compensated by hand during the incident. Then a replay would double
it — and whether that is harmless depends entirely on whether the consumer is
idempotent. §9.5's inbox filter makes *redelivery of the same `MessageId`*
safe, so a replay of this row is safe even if it partly succeeded before; a
manual action taken outside the system is not covered by it.

## Replaying

Both writes below, this one and the discard, need `sqlcmd -I`: the table
carries filtered indexes, which refuse a write under `QUOTED_IDENTIFIER OFF`
with Msg 1934. SSMS defaults to ON; `sqlcmd` does not.

```sql
-- One row at a time. Named by MessageId, never by a bare predicate over the
-- whole abandoned set: the set may hold rows in all three categories above.
UPDATE <schema>.OutboxMessages
SET
    Attempts    = 0,
    LockedUntil = NULL
WHERE MessageId = @MessageId
    AND ProcessedAt IS NULL;
```

The dispatcher picks it up on the next tick. Watch it rather than assuming:

```sql
SELECT
    MessageId,
    Attempts,
    ProcessedAt,
    LastError = LEFT(LastError, 500)
FROM <schema>.OutboxMessages
WHERE MessageId = @MessageId;
```

A `ProcessedAt` that fills in is a delivery. An `Attempts` that starts climbing
again is the second category above, and stopping to fix the cause is cheaper
than watching it reach ten a second time.

## Discarding

Only when the effect is confirmed produced another way, and only with the
decision written down somewhere durable.

```sql
UPDATE <schema>.OutboxMessages
SET ProcessedAt = SYSDATETIMEOFFSET()
WHERE MessageId = @MessageId
    AND ProcessedAt IS NULL;
```

Marking processed rather than deleting is deliberate: the row stays readable
until the retention purge removes it, so the decision remains auditable for the
retention window. **Never `DELETE`** — §9.4's purge predicate refuses to touch
unprocessed rows for exactly this reason, and a hand-written delete steps around
the one guard protecting them.

## Afterwards

An abandoned row means the retry policy did not fit the failure. Worth asking in
the postmortem: was forty minutes to the cap right for this dependency? The cap
lives once, as `OutboxDispatcher.MaxAttempts`, and §13.6's gauge reads that same
constant — so changing it moves the alert with it rather than leaving the two
disagreeing.
