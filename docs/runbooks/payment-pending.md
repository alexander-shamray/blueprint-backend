# Runbook — a payment pending past every wait

| | |
|---|---|
| Alert | `PaymentPendingOverdue`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | A check of a payment found it pending for longer than `ReconciliationMetrics.Overdue`, on any channel, in the alert's window |
| Signal | `payments.reconciliation.pending.age`, from `ReconciliationMetrics`, `src/Services/Payments/Payments.Infrastructure/Reconciliation` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

A customer started a payment more than two hours ago and Payments still holds
it as `Pending`: nothing has said it was paid, declined or cancelled. An
order waits `OrderFulfilmentSaga.PaymentTimeoutDelay` for its payment, or, where
its price is held, as long as the hold goes on, up to
`PriceHoldRules.OverallLimit` from its placing. It then waits one
`PaymentTimeoutDelay` more as it cancels, and the cancellation ends the
payment. An order whose price changed has its payment ended first, and is then
paid by another. So **a payment still pending at two hours belongs to an order that has
stopped waiting for it, or to one that never learned to stop**. If the provider
is holding the customer's money for it, nothing on this platform is about to
release it.

A payment whose `Sequence` is above zero is a supplement, which pays for a
proposal and not for the order, and no saga waits for it: the end of its
proposal ends it, or the order's cancellation does
([ADR-372](../backend-architecture/adr/ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)).
One below zero is a later attempt at the order's own payment, made after an
earlier one was ended
([ADR-413](../backend-architecture/adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)).

The alert reads what Payments' worker saw when it last asked the provider
([ADR-252](../backend-architecture/adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)),
so it fires on a payment the loop is still checking and says nothing of one
it is not.

## What is *not* affected

- **Every other payment.** The loop claims each due payment on its own row,
  and a payment it cannot end holds none of the others back.
- **New orders.** Authorisation is a command on the bus and does not pass
  through the loop.
- **Money already settled.** A pending payment has no verdict; an authorised
  or captured one is not counted here.

## Telling it from a customer who is still deciding

A redirect or a code the customer has not finished looks the same from the
provider: `pending`. The difference is the age. Within the wait above the order
may still be waiting and the customer may yet pay; past it, the order has given
up or is stuck. The alert's threshold sits past the longest such wait a hold's
shipped limit allows, which is why it needs no `for`. An operator who raises
that limit past it makes this alert fire on customers still deciding.

## Find the payments

```sql
SELECT
    i.OrderId,
    i.Sequence,
    i.Channel,
    i.Reference,
    i.Amount,
    i.Currency,
    i.CreatedAt,
    i.NextCheckAt,
    i.CheckAttempts,
    i.LockedUntil,
    s.ClosedAt,
    o.CancelledAt
FROM payments.PaymentIntents i
LEFT JOIN payments.PaymentOrders o
    ON o.OrderId = i.OrderId
LEFT JOIN payments.PaymentSupplements s
    ON s.OrderId = i.OrderId
    AND s.Sequence = i.Sequence
WHERE i.Status = 'Pending'
    AND i.CreatedAt < DATEADD(hour, -2, SYSDATETIMEOFFSET())
ORDER BY i.CreatedAt;
```

Run it against the `Payments` database. Each row is one payment; read it with
the order in Ordering.

| The row and its order | What it is | Where next |
|---|---|---|
| `CancelledAt` is null, and Ordering holds the order as cancelled | `OrderCancelled` never reached Payments | The `payments-events` queue and `payments-events_error` ([`error-queue.md`](error-queue.md)), then Ordering's broker lane ([`outbox-broker.md`](outbox-broker.md)) |
| `Sequence` is zero or below, `CancelledAt` is null, and Ordering holds the order as open | The saga has not ended the order | [`stuck-saga.md`](stuck-saga.md) |
| `Sequence` is above zero, `CancelledAt` and `ClosedAt` are null, and Ordering holds the order as open | The proposal is open still, or `OrderAmendmentClosed` never reached Payments | The proposal in Ordering; if it has closed, the `payments-amendment-events` queue and `payments-amendment-events_error` ([`error-queue.md`](error-queue.md)) |
| `ClosedAt` is set | Payments recorded the proposal's end and the payment did not end with it | The worker's and the API's error lines for that `OrderId`, below |
| `CancelledAt` is set | Payments recorded the cancellation and the payment did not end with it | The worker's and the API's error lines for that `OrderId`, below |
| `Reference` is null | Start has never answered for this payment, and each check issues it again | [`payment-reconciliation-faults.md`](payment-reconciliation-faults.md) |

Then ask what the checks are being told. A check that answers `pending` logs
nothing; one the loop could not apply logs an error naming the order:

```logql
{service_name="Payments.Worker"} |~ "(?i)<OrderId>"
```

The `(?i)` is needed: SQL Server prints the identifier in upper case and the
log line carries it in lower.

*"The provider holds the payment for order … as …, which was not applied"*
is a payment for [`payment-review.md`](payment-review.md), whose alert will be
firing beside this one. *"Reconciling the payment for order … failed"* is a
check that never reached an answer, for
[`payment-reconciliation-faults.md`](payment-reconciliation-faults.md).
Silence means the provider keeps answering `pending`.

## Fix it

- **A cancellation that never arrived.** Clear what held it by the runbook
  the table names. The event ends the payment when it is consumed, and the
  loop then asks about it as a cancelled one
  ([ADR-253](../backend-architecture/adr/ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)).
- **A provider that answers `pending` for a cancelled order.** Read the
  payment at the provider by its `Reference`. Whether to expire it there is
  the provider's procedure and the business's decision; Payments has no
  command that ends a payment by hand, and a row edited in place raises no
  event, so nothing downstream would learn of it.
- **Do not delete the row and do not clear `NextCheckAt`.** The check is what
  finds the money if the customer pays late.

## Closing it

The alert clears once no check in its window has seen a payment that old,
which happens when the payment ends or when the loop stops asking. **Only the
first is a fix**: with `payments-reconciliation` switched off
([ADR-113](../backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md))
or the worker down, the alert goes quiet and the payment is still pending.
Run the query again and close when it returns no row.
