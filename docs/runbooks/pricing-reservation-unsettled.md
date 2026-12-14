# Runbook — a pricing reservation nobody ended

| | |
|---|---|
| Alert | `PricingReservationsGivenUp`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any reservation given up in the last hour, by the call it was owed |
| Signal | `ordering.pricing.reservations.given_up`, from `PricingMetrics`, `src/Services/Ordering/Ordering.Infrastructure/Pricing` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Ordering, with whoever runs the pricing service ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**A customer may be told that a code they never used is used**, or a discount
somebody did use may be there to use again. The pricing service held something
for an order, such as a code's one use or a customer's points. Ordering then
asked it for `ExternalPricingHop.GiveUpAge` to spend that or to give it back,
the service never agreed, and Ordering has stopped asking
([ADR-352](../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

The alert's `call` label says which call it was:

| `call` | The order | What is wrong at the service |
|---|---|---|
| `release` | Cancelled, or never placed | It may still hold what nobody bought |
| `commit` | Confirmed | It has not recorded the discount as spent |

## What is *not* affected

- **The orders.** Each was placed at the price the service gave, and its
  payment, its stock and its delivery wait on none of this.
- **Placing new orders.** Those go through a client and a circuit of their own.
  Where they fail as well, customers are answered 503, and
  [`error-rate.md`](error-rate.md) is the page to work first.

## Telling a service that was down from one that refuses

The two leave the same row. One needs nothing but another try, and the other
will refuse that too. Ordering's log has the reason for each failed call:

```logql
{service_name="Ordering.Api"} |= "of the pricing reservation for order"
```

- **No answer, or a 5xx or a 429**, on every order at once: the service was down
  or overloaded for the day. Once it is back, *Send it again*.
- **A 401 or a 403**: the key. Put it right as
  [`docs/secrets.md`](../secrets.md) says, then *Send it again*. The same key
  asks for prices, so orders have been failing too, unless the service lets it
  price and not settle.
- **A 404 on a commit**: the service has no record of holding anything for that
  order. It lost the reservation or ended it by itself, and another try gets the
  same answer. *Settle it by hand*.
- **Any other answer**: a fault in the service, or in the connector in front of
  it. `docs/protocols/pricing-v1.yaml` takes a 204 and nothing else. It is
  mended there before anything is sent again.

## Find the reservations

Against Ordering's database:

```sql
SELECT
    r.OrderId,
    r.State,
    r.OwedSince,
    OrderStatus = o.Status,
    o.PlacedAt
FROM ordering.PricingReservations r
    LEFT JOIN ordering.Orders o
        ON o.Id = r.OrderId
WHERE r.State IN ('CommitGivenUp', 'ReleaseGivenUp')
ORDER BY r.OwedSince;
```

`OrderStatus` is null for an order that was never placed. The id is still the
one the service knows the reservation by.

More may be on their way. This counts what is still being asked for, and a
number that grows says the service is not back:

```sql
SELECT r.Owed, Reservations = COUNT(*), Oldest = MIN(r.OwedSince)
FROM ordering.PricingReservations r
WHERE r.State IN ('Kept', 'GivenBack', 'Committed')
    AND r.Attempts > 0
GROUP BY r.Owed;
```

## Send it again

Once the service answers, hand the rows back to the worker. It takes them at its
next pass, with a whole `GiveUpAge` ahead of each:

```sql
UPDATE ordering.PricingReservations
SET
    State         = CASE State WHEN 'CommitGivenUp' THEN 'Kept' ELSE 'GivenBack' END,
    Owed          = NULL,
    OwedSince     = NULL,
    NextAttemptAt = SYSDATETIMEOFFSET()
WHERE State IN ('CommitGivenUp', 'ReleaseGivenUp');
```

This is safe to repeat: the order's id is the key of every call, and a service
that already took one answers it the same way.

## Settle it by hand

Where the service will never take the call, have whoever runs it put the order
right on its side by the order's id: what a cancelled or unplaced order held is
freed, and what a confirmed one used is spent. Then delete the row, since
Ordering will not:

```sql
DELETE FROM ordering.PricingReservations
WHERE OrderId = @OrderId
    AND State IN ('CommitGivenUp', 'ReleaseGivenUp');
```

A confirmed order that is cancelled while its row stands is still sent its
release, which deletes the row. After you delete it there is none to send, so
tell them that too.

## How to close it

The alert clears an hour after the last reservation was given up, **whether or
not any was settled**. Close it on the table: the query under *Find the
reservations* returns nothing, and the count beside it is not growing.
