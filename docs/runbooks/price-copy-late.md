# Runbook — changed prices reach Ordering late

| | |
|---|---|
| Alert | `PriceCopyLate`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Two changed prices that took over two minutes to reach `ordering.ProductPrices`, within 30 minutes |
| Signal | `pricing.copy.lag`, from `PriceCopyMetrics`, `src/Services/Ordering/Ordering.Infrastructure/Projections` ([§13.3](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Ordering, with Catalog's where its outbox is the slow half ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**A buyer may have been charged the price before the change.** Ordering prices an order from
`ordering.ProductPrices`, its own copy of what Catalog says
([§6.6](../backend-architecture/06-cqrs.md)). Until a change reaches that copy, an order for the product is placed at
the old amount, and everything that compares against the copy compares against the old amount too. A price that went
up costs the shop the difference, and one that went down costs the buyer it.

**After a price cut, checkout may refuse orders.** The storefront's quote reads Catalog's new price, and an order sent
with that total is refused with `order.total_changed` while the copy still holds the higher one.

The metric is recorded when the copy changes, so **each late price has already arrived** when the alert fires. What is
open is whether the next one will be late as well.

## What is *not* affected

- **Placing orders after a price rise.** Each one succeeds, at the amount the copy held.
- **The lines an order already has.** Each keeps the price it was given, and a late change does not touch it. A product
  added to the order later takes the copy's price at that time. An unpaid order whose held price is checked is compared
  with the copy too, so there a late price does matter; nothing asks for that check yet
  ([ADR-420](../backend-architecture/adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)).
- **A product's first price.** It is not measured: before it the product could not be ordered at all, which is
  [`business-volume.md`](business-volume.md)'s case.

## What this alert cannot see

**A price that never arrives records nothing.** A quiet alert is therefore not proof that the copy is right. These see
the change while it is still on its way or once it is lost:

| Alert | Where the change is |
|---|---|
| `OutboxBrokerLaneStalled` on `Catalog.Api`, [`outbox-broker.md`](outbox-broker.md) | Still in Catalog's outbox |
| `QueueWithoutConsumer` on `ordering-catalog-events`, [`queue-backlog.md`](queue-backlog.md) | On the queue, and nothing reads it |
| `ErrorQueueDepth` on `ordering-catalog-events_error`, [`error-queue.md`](error-queue.md) | Refused by Ordering, and waiting for a person |

Work one of those first where it is firing. This alert then follows from it.

## How late, and is it over?

What each Ordering process has recorded since it started, by upper bound in seconds. `+Inf` less `120` is the number of
late changes:

```promql
sum by (le) (last_over_time(pricing_copy_lag_seconds_bucket{service_name="Ordering.Api"}[30m]))
```

What is waiting now:

```promql
sum by (queue) (rabbitmq_queue_messages{queue=~"ordering-catalog-events(_error)?"})
```

An empty queue and a count that has stopped rising say the delay is over. Go on, since the orders placed meanwhile are
still to be found.

## Telling a slow delivery from a repair

The two look the same on the graph. **Catalog's republish**
([ADR-090](../backend-architecture/adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md))
sends each price with the stamp of the product's newest event: the price change, or a rename, a suspension or a change
of identifiers after it. Where the copy already holds that price, nothing is recorded. Where it held a wrong one, the
correction is recorded at that stamp's age, usually days. A message replayed from the error queue is late in the same
way.

Catalog's outbox tells them apart. Against `Catalog`:

```sql
SELECT TOP (50)
    MessageId,
    ProductId = JSON_VALUE(Payload, '$.ProductId'),
    ChangedAt = JSON_VALUE(Payload, '$.OccurredAt'),
    StagedAt  = OccurredAt,
    ProcessedAt,
    Attempts,
    LastError
FROM catalog.OutboxMessages
WHERE MessageType = 'Common.Contracts.Catalog.V1.PriceChanged'
    AND (ProcessedAt IS NULL OR ProcessedAt > DATEADD(hour, -2, SYSDATETIMEOFFSET()))
ORDER BY OccurredAt DESC;
```

- **`StagedAt` well after `ChangedAt`**: a republish. The copy was wrong from `ChangedAt` or earlier until now, so find
  out why the first message was lost: [`error-queue.md`](error-queue.md), and Catalog's rows at the attempt cap in
  [`outbox-abandoned.md`](outbox-abandoned.md).
- **`ProcessedAt` minutes after `StagedAt`, or null**: Catalog was slow to send. `LastError` says why where it tried
  and failed. Work [`outbox-broker.md`](outbox-broker.md) for Catalog.
- **`ProcessedAt` within seconds of `StagedAt`**: Catalog sent it in time, and the delay is on Ordering's side.

## Where on Ordering's side

Take a `MessageId` from the list. Against `Ordering`:

```sql
SELECT MessageId, Endpoint, HandledAt
FROM ordering.InboxMessages
WHERE MessageId = @MessageId;
```

`HandledAt` is when the copy had it. Between `ProcessedAt` and that instant the change was on `ordering-catalog-events`
or being retried, and Ordering's log says which:

```logql
{service_name="Ordering.Api"} |~ "R-RETRY|R-FAULT" |~ "ordering-catalog-events"
```

- **Lines for that time**: the write failed and was tried again. The entry's `exception_message` field names the cause,
  most often the database: [`latency.md`](latency.md) where everything on it was slow.
- **No lines**: the message waited. Either Ordering was not running or not connected, which its restarts and the
  queue's consumer count show, or it had more to read than it could, which is
  [`queue-backlog.md`](queue-backlog.md).

**Two clocks take part.** The change is stamped by Catalog and measured by Ordering. A Catalog clock that runs ahead
makes a late change look on time, and one that runs behind makes every change look late by the same amount. Every change
late by one steady amount is a clock to put right and not a delivery.

## Which orders were priced at the old amount

For each late product, between the `ChangedAt` and the `HandledAt` found above. A republish's `ChangedAt` may be later
than the price change, so there start from when the first message was lost. Against `Ordering`:

```sql
SELECT
    o.Id,
    o.PlacedAt,
    l.UnitPriceAmount,
    l.UnitPriceCurrency
FROM ordering.OrderLines l
    INNER JOIN ordering.Orders o
        ON o.Id = l.OrderId
WHERE l.ProductId = @ProductId
    AND o.PlacedAt >= @ChangedAt
    AND o.PlacedAt < @HandledAt
ORDER BY o.PlacedAt;
```

An order placed earlier and changed in that time may have taken the old price for a product added to it. The outbox
still holds those changes until its purge, and a proposed one was priced when it was proposed, whenever it is accepted:

```sql
SELECT
    m.OccurredAt,
    m.MessageType,
    l.OrderId,
    l.UnitPriceAmount,
    l.UnitPriceCurrency
FROM ordering.OutboxMessages m
    INNER JOIN ordering.OrderLines l
        ON l.OrderId = TRY_CONVERT(uniqueidentifier, JSON_VALUE(m.Payload, '$.OrderId'))
WHERE m.MessageType IN (
        'Common.Contracts.Ordering.V2.OrderAmended',
        'Common.Contracts.Ordering.V2.OrderAmendmentProposed')
    AND m.OccurredAt >= @ChangedAt
    AND m.OccurredAt < @HandledAt
    AND l.ProductId = @ProductId
ORDER BY m.OccurredAt;
```

A line that was on the order before the change is listed too, and its price is its own.

What to do about them is the shop's decision, and not this page's. A buyer may have been shown Catalog's new price and
charged the old one: only an order sent with the total it was quoted is held to not costing more than that.
**Do not edit a price in `ordering.ProductPrices` by hand.** The next event overwrites it, or is refused for being
older than the edit.

## How to close it

The alert clears once the last half hour holds fewer than two late changes, **whether or not the cause is gone**: a shop
that changes no price for half an hour records nothing. Close it when the cause is found and a price changed since
then arrived in time. The table under *Telling a slow delivery from a repair* shows such a change, and *Where on
Ordering's side* its `HandledAt`. With no change to look at, change the price of a product nobody buys.
