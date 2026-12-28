# Runbook — local lane stalled

| | |
|---|---|
| Alert | `OutboxLocalLaneStalled`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | `outbox.oldest.age{lane="Local"}` > 30 seconds |
| Signal | `OutboxMetrics`, in the namespace `Common.Infrastructure.Outbox` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The service team ([§13.8](../backend-architecture/13-observability.md)) |

## Whose service

The alert fires for whichever service exports the gauge, and every example
below is Ordering's. [`outbox-broker.md`](outbox-broker.md#whose-service) says
how to read one for another service.

## What it means

Read models this service feeds **from its own domain events** are stale. Users
are seeing missing or outdated list data while the write side is perfectly
healthy — an order that was placed successfully does not appear in a listing.
Ordering's lane also arms the timer of an amendment put to the customer, so a
stalled one leaves an unanswered proposal open past its time
([ADR-335](../backend-architecture/adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)),
and it asks Payments for the payment an accepted one waits for
([ADR-379](../backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)).

Thirty seconds is the threshold because the local lane is in-process: but for
those two there is no network hop, `ProjectionInvoker` runs in the dispatcher's
own scope, and anything past a few seconds already means something is wrong.

## Which read models this does *and does not* cover

This is the distinction that sends people looking in the wrong service, so check
it before anything else.

- **Covered**: projections fed by this service's own domain events on the local
  lane — §6.6's `OrderSummaries` shape.
- **Not covered**: read models fed by *another* service's contract.
  `ordering.ProductPrices` is the worked case — it is written by
  `ProductPriceProjection` from Catalog's integration events, which arrive over
  the broker at `ordering-catalog-events` and **never touch this lane**.
  `ordering.Products` is the second, written by `ProductNameProjection` from
  `ProductPublished` on that queue and `ProductRenamed` on
  `ordering-product-names`. **Its two failures look different, and telling
  them apart is the whole of the triage.** A *missing* row — no publication or
  rename of that product has been applied — shows a packer a line with no
  `productName`, and the packing search does not find the product; Catalog's
  republish fills it
  ([E.4.6](../backend-architecture/appendix-e-reference-domain.md#e46-the-price-projections-rebuild)).
  A *stale* row — a rename Catalog published and this table has not applied —
  returns the previous name, which is the wrong one and looks entirely healthy.
  `ordering.ProductBarcodes` is the third, written by
  `ProductBarcodeProjection` from `ProductPublished` and, on
  `ordering-product-identifiers`, `ProductIdentifiersChanged`. A missing or
  stale one shows as a scan that finds nothing, or the wrong product, in the
  packing search, and the same republish fills it. If its rows were lost and
  those of `ordering.ProductBarcodeStamps` were not, empty the stamps first, or
  the republish is refused as already applied.

This alert never fires for any of the three. A price that reached
`ordering.ProductPrices` late has an alert of its own, `PriceCopyLate`, and
[`price-copy-late.md`](price-copy-late.md) is its procedure, which also names
the alerts that see a price still on its way. Those see the other two's events
as well, on `ordering-catalog-events` and on `ordering-product-names` and
`ordering-product-identifiers`, but nothing measures how late their rows are
([§13.7](../backend-architecture/13-observability.md)).

## Find the throwing handler

A local-lane stall is nearly always one projection handler throwing, and the
dispatcher's own log names it. Read it in Grafana's Explore, on the Loki data
source, over the last fifteen minutes; the hosts log through OpenTelemetry alone
([§13.4](../backend-architecture/13-observability.md)), so `kubectl logs` shows
nothing.

```logql
{service_name="<the alert's service_name>"} |~ "Outbox message .* failed"
```

Then read the row's own record of it — `LastError` is the first 2000 characters
of the exception:

```sql
SELECT TOP 10
    Id,
    MessageId,
    MessageType,
    Attempts,
    LockedUntil,
    LastError = LEFT(LastError, 2000)
FROM <schema>.OutboxMessages
WHERE ProcessedAt IS NULL
    AND Lane = 'Local'
ORDER BY OccurredAt;
```

The causes, in the order they occur:

- **Schema drift after a migration.** The handler writes a column the migration
  renamed or dropped. `SqlException` names it. This is the case where rolling
  the *code* forward is right and rolling the schema back is wrong.
- **A read-model deadlock.** §6.6's `MERGE` takes `HOLDLOCK`; two writers on
  overlapping ranges under load can still deadlock, and SQL Server picks a
  victim. Deadlocks are retried by the dispatcher's backoff, so a *transient*
  one clears itself — a persistent one is a range the projection is contending
  with itself over.
- **A genuine bug in the handler.** A null the projection did not expect, or a
  payload shape that changed. The `MessageType` column plus §9.4's
  `MessageTypeMap` tells you which type to read.
- **The broker, for a row that sends.** Ordering's
  `OrderAmendmentProposedDomainEvent`, and its
  `OrderAmendmentAcceptedDomainEvent` with a supplement, send to RabbitMQ from
  this lane ([§9.6](../backend-architecture/09-messaging.md)), so they fail
  while the broker does. Where it blocks rather than refuses, the row is handed
  back uncharged with a `LastError` naming `BrokerBlockedException`, and the
  log's line is `Outbox publish blocked`, not the one above; the lane's other
  rows go on. Work [`outbox-broker.md`](outbox-broker.md).

## A row that is stuck but not throwing

If `LastError` is null and `Attempts` is 0 while the age climbs, the dispatcher
is not getting to the row at all:

```sql
SELECT TOP 50 Lane, Id, OccurredAt, Attempts, LockedUntil
FROM <schema>.OutboxMessages
WHERE ProcessedAt IS NULL
    AND LastError IS NULL
ORDER BY LockedUntil DESC;
```

A failure writes its backoff into the same `LockedUntil` the claim's lease uses,
and writes `LastError` with it, so a row with no `LastError` holds a lease or
nothing: `Attempts` 0 has never been claimed, and above 0 the claim that counted
it set the lease. A `LockedUntil` far in the future on such a row, on a pod that
has since restarted, is a stale lease — the claim leases for 60 seconds, so it
resolves itself within a minute. Anything longer than that is worth escalating
rather than waiting out.

## Serving from the write model meanwhile

**A judgement call, and it is usually no.** §6.6's whole argument is that a
projection is a second copy of the truth with its own rebuild procedure;
temporarily pointing a query handler at the aggregate means a second read path
that has not been tested and will outlive the incident. Prefer to fix the
handler.

Where the staleness is customer-visible and the fix is not minutes away, say so
explicitly in the incident channel rather than shipping a quiet fallback.

## Replaying a projection from scratch

Local-lane rows are still in the outbox until the retention purge removes them
(§9.4, seven days by default), so a rebuild inside that window needs no
republish — reset the rows and let the dispatcher redeliver. **A replay fills
what is missing; it does not correct what is there**, as the paragraph after
the two statements says.

**`ProcessedAt` has to be cleared, and that is the whole difference between the
two operations.** Retrying a *stuck* row needs only the attempt counter and the
lease reset, because the dispatcher's claim already selects it. A **rebuild**
replays rows that were delivered successfully, and those carry a `ProcessedAt`
— so a predicate of `ProcessedAt IS NULL` selects exactly the rows that do not
need rebuilding and none of the ones that do.

Both writes below need `sqlcmd -I`: the table carries filtered indexes, which
refuse a write under `QUOTED_IDENTIFIER OFF` with Msg 1934. SSMS defaults to
ON; `sqlcmd` does not.

```sql
-- Retrying one stuck row: it is already claimable, so only the backoff moves.
UPDATE <schema>.OutboxMessages
SET
    Attempts    = 0,
    LockedUntil = NULL,
    LastError   = NULL
WHERE ProcessedAt IS NULL
    AND Lane = 'Local'
    AND MessageId = @MessageId;
```

```sql
-- Rebuilding from retained rows: ProcessedAt is what makes them eligible again.
-- Bound it — by time, by message id, by type — and read what you are about to
-- replay first. Unbounded, this redelivers every local-lane row inside the
-- retention window, in one burst, through a handler you have just changed.
UPDATE <schema>.OutboxMessages
SET
    ProcessedAt = NULL,
    Attempts    = 0,
    LockedUntil = NULL,
    LastError   = NULL
WHERE Lane = 'Local'
    AND OccurredAt >= @RebuildFrom
    AND MessageType = @MessageType;
```

**Projections must be idempotent for this to be safe**, and §6.6 requires it —
the `MERGE` and its out-of-order guard are what make a replay a no-op rather
than a double count. If the handler you are replaying is not idempotent, that is
the defect, not the stall.

**That same guard is why a replay does not repair a wrong row.** For a row that
exists, `OrderSummaryProjection`'s `MERGE` writes `PlacedAt` only while it is
null, moves `Status` and `UpdatedAt` only for a later `OccurredAt`, and keeps
the stored `ConfirmedAt` and `CancelReason`. A replayed event carries the same
`OccurredAt` as the row, so after a handler fix the values the old handler wrote
stay, the outbox rows are marked processed, and the gauge below falls to zero
all the same. To correct a row, delete the affected `ordering.OrderSummaries`
rows first, bounded as the `UPDATE` above is, and read them before they go.
Deleting a row also resets its `PlacedCounted`, `CancelledCounted` and
`FulfilmentCounted` flags, so the redelivery records the placed, cancelled and
fulfilled metrics (§13.3) again: say so in the incident record.

Past the retention window there is no replay from the outbox, and the rebuild is
whatever §6.6 records for that projection.

## Closing it

Watch the gauge, not the log:

```promql
max by (service_name) (outbox_oldest_age_seconds{lane="Local"})
```

It should fall to near zero, and for a rebuild that is not the end: the gauge
reads the lane, not the read model, so spot-check a row you meant to correct
against its source. If it falls and the pending count stays high, the
oldest row is moving but the lane is not keeping up — that is
[`outbox-growth.md`](outbox-growth.md).
