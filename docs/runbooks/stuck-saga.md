# Runbook — stuck saga

| | |
|---|---|
| Alert | `StuckProcess` |
| Condition | An instance has been in one state for longer than its service's limit for it |
| Signal | `business.process.overdue`, by `process` and `state` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The service team ([§13.8](../backend-architecture/13-observability.md)) |

## Which process

The rule is every service's
([ADR-277](../backend-architecture/adr/ADR-277-a-process-answers-its-state-in-one-shape-and-one-gauge-says-how-long-past-its-limit-it-is-2527.md)),
so read its `process` label first. `order-fulfilment` is Ordering's saga, and
the rest of this page is its procedure. Another name is a process of the
service the `service_name` label gives: that service's own `ProcessState` read
says what one instance waits for, and its team keeps the procedure.

**A series that is absent is a read that failed, not a healthy process.** The
service logs `Overdue gauge read failed for process` at each collection it
omits, and the queries below read the table directly either way.

## What it means

An order has entered §9.6's fulfilment saga and stopped advancing. Payment may
be taken, stock may be reserved, and nothing is moving it forward.

**The limit is an hour past the timer that should have ended the state**, so
each state has its own. `AwaitingStock` times out in 5 minutes,
`AwaitingConfirmation` in 10, and `AwaitingPayment` in 15, or, where the order's
price is held, when the hold ends, which each extension moves and
`PriceHoldRules.OverallLimit` bounds. The gauge takes the longer of the two for
every order, so a lost timer on an order with no held price is reported later
than an hour past it. `EndingPayment` times out in 15 minutes, and
`AwaitingPrice` when the customer's time to answer ends, or at the order's limit,
and then once more after 15. `Compensating` holds for at most 15 past the moment it is
entered — its release wait is 10 minutes,
and a payment verdict it is still owed is bounded by a 15-minute wait of its
own. `Confirmed` is the wait on Shipping, and its timeout is **three days** by
design, so an hour there is the healthy path and the alert says nothing for
three days and an hour. A despatch that genuinely expires escalates to
[`order-review.md`](order-review.md), never here.

So the alert always says the same thing, **a timer fired late, was lost, or
moved nothing**, and the `state` label says which:

- **A short state** → read the table below for which peer owes the answer, and
  why the timer behind it did not act.
- **`Confirmed`** → the despatch deadline itself passed without escalating, and
  `OrdersAwaitingReview` cannot fire for it, because that timeout is what
  creates the review row. Go straight to the scheduler section; this is a lost
  timeout, not a slow shipper.

## Find them

**For one order, ask the service first**: `GET /api/v1/orders/{id}/saga` with
an `orders:saga-read` token answers the instance's `state`, `since` when, what
it `waitsFor`, `startedAt` and `cancelReason` without database access, and
[§9.6](../backend-architecture/09-messaging.md)'s *Reading the saga's state*
says what each code in `waitsFor` is and which buyer status agrees with each
state. The query below is for the many, and for the flags that read does not
carry.

The state machine persists to `ordering.OrderFulfilmentStates` through
MassTransit's EF repository (§9.6).

```sql
SELECT
    OrderId        = s.CorrelationId,
    s.CurrentState,
    s.StartedAt,
    s.StateEnteredAt,
    OverdueMinutes = DATEDIFF(minute, COALESCE(s.StateEnteredAt, s.StartedAt), SYSDATETIMEOFFSET()) - l.Minutes,
    s.CancelReason,
    s.PaymentVerdictOutstanding,
    s.StockReleaseSettled,
    s.CancellationObserved
FROM ordering.OrderFulfilmentStates s
INNER JOIN (
    VALUES
        ('AwaitingStock', 65),
        ('AwaitingPayment', 120),
        ('EndingPayment', 75),
        ('AwaitingPrice', 135),
        ('AwaitingConfirmation', 70),
        ('Confirmed', 4380),
        ('Compensating', 75)
) l (State, Minutes)
    ON l.State = s.CurrentState
WHERE DATEDIFF(minute, COALESCE(s.StateEnteredAt, s.StartedAt), SYSDATETIMEOFFSET()) >= l.Minutes
ORDER BY OverdueMinutes DESC;
```

**The minutes are the limits the gauge uses**, each the state's longest timer,
or for `AwaitingPrice` its two waits together, and `FulfilmentProcessStats.Margin`; a host that sets a
delay under `Saga`, or `Ordering:PriceHold:OverallLimit`, has moved its own limit with it, and the list here has
not moved. `StateEnteredAt`
is `NULL` for an instance an older release wrote. The gauge and this query then
count from `StartedAt`, which is early by at most the waits before the state
and never late; read that row's `OverdueMinutes` as an upper bound. Through a
rolling deploy a non-null value can also be older than the last transition,
until that instance's next transition under the new release
([§9.6](../backend-architecture/09-messaging.md), *Reading the saga's state*).

**A finalised saga has no row.** MassTransit deletes the instance on
`Finalize`, so anything this returns is by definition unfinalised and the query
needs no completion predicate.

**`PaymentVerdictOutstanding` and `StockReleaseSettled` are the diagnosis for
a `Compensating` row and say nothing anywhere else.** That state finalises only
when both of its halves have settled, and `CurrentState` cannot say which one
is still open. A row with `StockReleaseSettled = 1` has already had its
`CancelOrder` sent and is holding for Payments; a row with
`StockReleaseSettled = 0` has sent nothing yet, whatever the verdict flag says.
In every other state `PaymentVerdictOutstanding` merely records that
`AuthorisePayment` went out and no answer has come back — true and not a join.

**`CancellationObserved` is the opposite: it means nothing in `Compensating`
and is the whole diagnosis in the states that can carry it.**
[§3.2](../backend-architecture/03-bounded-contexts.md) has Inventory consuming
`OrderCancelled` directly
([ADR-029](../backend-architecture/adr/ADR-029-inventory-releases-on-the-cancellation-not-on-the-sagas-word.md)),
so a `StockReleased` arriving in a state that sent no `ReleaseStock` proves a
cancellation reached Inventory before this saga consumed its own copy — and
since [#143](https://github.com/alexander-shamray/blueprint-backend/issues/143)
the machine records that on the instance instead of absorbing it. A `1`
therefore reads as **a cancellation is in flight and this instance knows**. It
is never cleared, so it says nothing about how long ago that was.

Group by `CurrentState` first — one stuck order is a message; twenty in the same
state is a dependency.

## Read the state, then ask what it is waiting for

Every state but one waits on a single answer, and the timeout behind it should
already have fired. Two may arm a second timeout after the first: `AwaitingPrice`,
and `AwaitingPayment` where the price is held. `Compensating` is the exception,
waiting on two answers at once, and the table says so.

| State | Waiting for | Timeout | If the timeout fires |
|---|---|---|---|
| `AwaitingStock` | `StockReserved` from Inventory | 5 min | Cancels the order, `stock_timeout` |
| `AwaitingPayment` | `PaymentAuthorised` / `PaymentDeclined`; or, where the order's price is held and the hold has ended, **Ordering's own** answer to `CheckHeldPrices` | 15 min, or the end of the hold and then 15 min | Cancels and releases stock, `payment_timeout`; at the end of a hold it asks first |
| `EndingPayment` | `PaymentAttemptEnded` from Payments, or its verdict where the customer paid first | 15 min, less where the order's limit is nearer | Cancels and releases stock, `payment_timeout` |
| `AwaitingPrice` | `OrderRepriced` or `OrderCancelled` from **Ordering itself**, which waits for its customer where the price rose | The end of the proposal, or the order's limit; then 15 min | Sends `ExpirePriceWait`; the second time cancels and releases stock, `payment_timeout` |
| `AwaitingConfirmation` | `OrderConfirmed` from **Ordering itself** | 10 min | Escalates to `OrderReviews`, `not_confirmed` |
| `Confirmed` | `ShipmentDispatched` from Shipping | 3 days | Escalates to `OrderReviews`, `not_despatched` |
| `Compensating` | `StockReleased` from Inventory, **and** a payment verdict from Payments wherever one is still owed | 10 min on the stock half, 15 min on the verdict | Stock: cancels the order and escalates, `stock_not_released`. Verdict: stops waiting, no row |

**`Compensating` finalises when both halves have settled, not when either
does.** It is reached from `AwaitingPayment` with `AuthorisePayment` already
sent, so Inventory and Payments can both owe an answer and
[§9.4](../backend-architecture/09-messaging.md) orders nothing between them.
Each stock exit — `StockReleased`, or the release timeout giving up on it —
sends `CancelOrder` and finalises *only if* no verdict is outstanding; each
payment arrival — `PaymentAuthorised`, `PaymentDeclined`, or the payment
timeout — clears the verdict and finalises *only if* the stock half has
settled. So a `Compensating` row past ten minutes is not by itself a lost
release.

**Only some doors into the state owe a verdict, which is why the table hedges
rather than asserting.** A cancellation arriving in `AwaitingPayment` or
`EndingPayment` and either state's timeout enter `Compensating` with Payments still
unanswered — the timeout deliberately leaves the obligation standing and arms
the wait once more, because a PSP that has not answered has not declined. A
decline does not, and neither does anything arriving through
`AwaitingConfirmation`, because a `PaymentAuthorised` is what got it there, or
through `AwaitingPrice`, because a `PaymentAttemptEnded` is. That event settles
the verdict in `Compensating` too.

**A `1` in `CancellationObserved` changes what the row is waiting for, and in
four states it is a new way for a saga to sit still.** The instance has seen an
early `StockReleased`, so it knows a cancellation is in flight, and every
forward transition in those states asks before acting (#143):

- **`AwaitingStock`** — a `StockReserved` arriving now is **withheld**: no
  `AuthorisePayment`, no transition, and the instance stays here. What it is
  waiting for is the saga's own copy of the `OrderCancelled`, whose branch in
  this state compensates properly. **`StockTimeout` is deliberately left
  armed** and is the backstop: the five-minute wait armed when the order was
  placed still fires, cancels the order with `stock_timeout` — a no-op the
  aggregate absorbs, the customer's cancellation having committed already —
  and finalises, so nothing sits here indefinitely.
- **`AwaitingPayment`** — a `PaymentAuthorised` arriving now clears the
  verdict, raises `payment_authorised_during_compensation` and **withholds
  `ConfirmOrder`**; the instance stays here, waiting for the same cancellation.
  **`PaymentTimeout` is deliberately left armed** — the wait armed when
  `AuthorisePayment` was sent, or moved by the last extension of a held price,
  still fires and compensates exactly as it would have. A row here with `CancellationObserved = 1` and
  `PaymentVerdictOutstanding = 0` has already escalated the money: expect a
  review row ([`order-review.md`](order-review.md)), and do not read the
  cleared verdict as nothing having happened.
- **`EndingPayment`** — as `AwaitingPayment`, with `PaymentEndTimeout` the
  backstop. A `PaymentAttemptEnded` arriving now compensates instead of asking
  for a new price.
- **`AwaitingPrice`** — an `OrderRepriced` arriving now compensates instead of
  starting a payment, and so does `PriceTimeout`, without asking the order.
- **`AwaitingConfirmation` and `Confirmed`** — nothing is withheld, and the
  flag adds a `cancelled_after_confirmation` row on two different kinds of
  exit. A `ShipmentDispatched` still sends `MarkOrderShipped` and
  **finalises**, so the row is written on the way out and the instance is
  gone. An `OrderConfirmed` in `AwaitingConfirmation` raises the same row and
  then **transitions to `Confirmed`**, so the instance is **alive** and can
  sit out the three-day despatch wait — which is the one path where this flag
  and a long-lived row go together.

  So a row in `Confirmed` with `CancellationObserved = 1` is **not** an
  instance sitting still because of the flag: it is waiting on Shipping, as
  any confirmed order does, with a cancellation already escalated. Read the
  `OrderReviews` row before treating it as a stall.

**Past the limit this alert measures, an instance withholding a forward step is
a missing timeout rather than a missing cancellation.** Neither backstop
outlasts the limit, so an instance past it in `AwaitingStock`,
`AwaitingPayment`, `EndingPayment` or `AwaitingPrice` has outlived the wait that was supposed to end it whatever
the flag says — the scheduler section below is the procedure, and the
cancellation is the second thing to chase rather than the first.

**A saga older than every timeout its state is waiting on is a timeout that
did not arrive**, and that is a different fault from the peer being slow. It
is still the first thing to check, because it has one cause far more often
than not. For `Compensating` "every timeout" means both of them, so read
`StockReleaseSettled` and `PaymentVerdictOutstanding` for which half is open.
Past the limit this alert measures, both waits have long expired either way, so
a live `Compensating` instance there is a missing timeout whichever it is.

**`AwaitingConfirmation` is the exception to everything below, because there is
no peer.** The saga sent `ConfirmOrder` to Ordering's own `ordering-commands`
queue and is waiting for the `OrderConfirmed` the aggregate publishes when it
commits — so a saga stuck there is **this service** failing to consume its own
command, and the scheduler section below is the wrong place to start. Go
straight to `ordering.OutboxMessage` further down — MassTransit's table, not
the query over §9.4's `ordering.OutboxMessages` — and look for a
`ConfirmOrder` that never left; no row is the normal state once it was sent,
so then look at whether `ordering-commands` is being drained at all, and at
its error queue. The aggregate *refusing* the command does not land here:
that is a `Rule` failure `CommandConsumer` acks, and the cancellation behind
it moves the saga to `Compensating` on its own event.

**In `AwaitingPrice` the peer is this service too.** The saga sent `RepriceOrder`,
and then `ExpirePriceWait`, to `ordering-commands`. Look for them where the
paragraph above looks for a `ConfirmOrder`. A row in `ordering.OrderPriceProposals`
still `Open` past its `ExpiresAt` says that the second was never consumed. Do not
publish an `OrderRepriced` by hand: it states a price the order did not take, and
starts a payment for it.

## Before Ordering is rolled back

A release that does not know `EndingPayment` and `AwaitingPrice` cannot read an
instance in either: its deliveries fault, and the order stays as it is. So the
price hold is switched off and drained before a roll-back past the release that
brought them
([ADR-428](../backend-architecture/adr/ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)).

1. Set the chart's `priceHold.enabled` to `false`. Orders placed from then on are
   held to no time. Those already placed keep their deadlines.
2. Wait until this returns no row. It takes `PriceHoldRules.OverallLimit` from the
   last held order's placing and half an hour more, at the longest.

   ```sql
   SELECT s.CorrelationId, s.CurrentState, s.PriceLimit
   FROM ordering.OrderFulfilmentStates s
   WHERE s.CurrentState IN ('EndingPayment', 'AwaitingPrice')
      OR (s.CurrentState IN ('AwaitingStock', 'AwaitingPayment') AND s.PriceHeldUntil IS NOT NULL);
   ```

3. Roll back. The columns stay, and the release before reads and writes the table
   without them.

## The timeout scheduler is the usual culprit

[ADR-021](../backend-architecture/adr/ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)
schedules every saga timeout on RabbitMQ's **delayed message exchange**, which
is why §14.1's RabbitMQ is an infrastructure image that is *built* rather than
pulled. Three ways that breaks, all of which look like a hung saga:

1. **The plugin is missing.** A broker replaced with a stock image does **not**
   silently drop the scheduled message — measured, and recorded in
   `deploy/compose/rabbitmq/Dockerfile`. The bus starts clean; the first
   `.Schedule(…)` fails `exchange.declare` with `precondition_failed: unknown
   exchange type 'x-delayed-message'`, and **MassTransit then retries the
   topology for ever**. The call never returns, the transition never completes,
   and the only trace is a channel error in the **broker's** log every few
   seconds while the service stays healthy and quiet.

   That distinction is what you look for: not a missing message, but a
   repeating channel error on RabbitMQ and a saga frozen mid-transition.

   ```bash
   # The exchange types the node offers, through the port-forward and curl
   # config error-queue.md sets up. -f makes a refused credential fail
   # aloud, so no output after a success, and only then, means the plugin
   # is absent.
   curl -fsS --config "$HOME/.rabbit.curl" http://localhost:15672/api/overview |
     grep -o '"name":"x-delayed-message"'
   kubectl -n <ns> logs deploy/rabbitmq --since=10m | grep -i 'precondition_failed\|x-delayed-message'
   ```

   Not `rabbitmq-plugins` through `kubectl exec`: that needs `pods/exec` on the
   broker and its Erlang cookie, which is full control of the node.

2. **The scheduler is not registered.** A registration nothing resolves at
   startup fails at the first message, not at boot — `ValidateOnBuild` never
   constructs an open generic and no host resolves a scheduler while it boots,
   so the service connects, declares, and reports ready with no scheduler at
   all. This is recorded in [`docs/lessons.md`](../lessons.md) as a lesson
   because it cost a debugging session: the symptom is timeouts that never
   arrive and a log that says nothing.

3. **The broker lost its delayed messages.** A delayed exchange holds them in a
   node-local store; a node that was rebuilt loses whatever was pending, and so
   does one moved off RabbitMQ 4.1 by any path but
   [`UPGRADE.md`](../../deploy/compose/rabbitmq/UPGRADE.md)'s. Nothing reports this — the
   messages simply never arrive.

If the plugin and registration are fine, check the broker lane is moving at
all: a stalled outbox means messages are not leaving the service, which is
[`outbox-broker.md`](outbox-broker.md) rather than this.

> **The saga's own `Send`s are not in the lane that runbook drains, and this
> page said they were.** §9.4's `ordering.OutboxMessages` holds what a
> **handler** stages; a saga sends on the bus, so its `CancelOrder`,
> `ConfirmOrder`, `FlagOrderForReview` and scheduled expiries never appear
> there. Since
> [ADR-032](../backend-architecture/adr/ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)
> they are written to `ordering.OutboxMessage` — MassTransit's table, singular
> — in the transaction that commits the instance, and delivered after it. Two
> tables, two mechanisms, and the one to look in is decided by *who sent the
> message* rather than by which order it concerns.

## Or the peer never answered

If timeouts are working and the saga is younger than every timeout its state
is waiting on, it is simply waiting and there is nothing wrong yet — which for
a `Compensating` instance holding an outstanding verdict means the payment
wait as well as the release one. If it is *older* and the timeout fired
but the state did not change, look for the command that was sent:

```sql
SELECT
    MessageId,
    MessageType,
    Lane,
    Attempts,
    ProcessedAt,
    LastError = LEFT(LastError, 500)
FROM ordering.OutboxMessages
WHERE CorrelationId = @OrderId
ORDER BY OccurredAt;
```

**That table is the wrong one for a command the saga sent, and the query is
kept because the row it *does* find is still worth having.** What
`ordering.OutboxMessages` holds is what a handler staged — an `OrderCancelled`
that the `CancelOrder` produced, for instance — so a row here proves the
command was consumed and the aggregate moved. Its **absence** proves nothing
about the command, only that nothing downstream of it has committed yet.

**For the command itself, look in `ordering.OutboxMessage`** — MassTransit's
table, singular, where
[ADR-032](../backend-architecture/adr/ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)
puts every `Send` and `Schedule` a transition makes, in the instance's own
transaction. Rows there are delivered after that transaction commits, and each
is joined to its triggering delivery through `InboxMessageId`/`InboxConsumerId`
into `ordering.InboxState`, whose `LastSequenceNumber` is how far that
delivery's sends have got. **These are MassTransit's tables, and what this
repository runs against them is the factory that opens the outbox's
transactions and the inbox's cleanup** — which is not the same as their
being inert, and the difference matters at 3am. The running service writes
them through the library's own outbox filter, in transactions this service's
`SagaOutboxContextFactory` opens
([ADR-174](../backend-architecture/adr/ADR-174-the-saga-outbox-runs-two-transactions-a-message-1603-supersedes-adr-032s-default-delivery-limit.md)),
the first committing the instance, and then clears them by two different
mechanisms:

- A row in `ordering.OutboxMessage` is **removed by the outbox middleware once
  the message reaches the transport.** So a row here going away means the
  command was *sent*, and finding none is the normal steady state rather than
  evidence of a purge.
- A row in `ordering.InboxState` is removed by Ordering's hosted
  `SagaInboxCleanupService`, on a timer, once the duplicate-detection window
  has passed since its delivery, which stands in for the library's own
  cleanup
  ([ADR-182](../backend-architecture/adr/ADR-182-masstransits-inbox-is-cleaned-up-by-this-service-bucket-by-bucket-1634-supersedes-adr-032s-library-cleanup.md)).
  That service deletes from **this table only**, and never a row whose
  `Delivered` is null. One replica runs it at a time, and it leaves a bucket
  for its next pass rather than wait on a lock past
  `SagaInboxCleanupService.LockTimeout`, so under load the table can
  hold rows past the window until the load eases
  ([ADR-189](../backend-architecture/adr/ADR-189-saga-inbox-cleanup-runs-on-one-replica-and-yields-to-lock-waits-1671-adding-to-adr-182.md)).

`ordering.OutboxState` is the third table and is not part of either story:
it belongs to the bus-side outbox, `UseBusOutbox()` is deliberately not called,
and so **nothing writes, reads or prunes it in this deployment.** It exists
because `OutboxMessage.OutboxId` carries a foreign key to it. An empty
`ordering.OutboxState` is the design; do not spend an incident on it.

§9.4's `RetentionPurgeService` — which prunes *our* tables — reads none of
the three. What this repository has no query for, it also has no opinion
about: read the library's schema before drawing a conclusion from a column.
What is settled here is *which* table to open. **Before ADR-032 there
was no table to look in at all**, which is what made a lost command
indistinguishable from a command nobody sent — the defect
[#128](https://github.com/alexander-shamray/blueprint-backend/issues/128)
closed.

**For a saga in `AwaitingConfirmation` this is the first table to open rather
than the last**, and what it is looking for is a `ConfirmOrder`. There is no
peer to have gone quiet: the command is Ordering's own, so a row still sitting
here unsent — or, with none, a command sent and never consumed, which the
`ordering-commands` queue depth and its error queue show — is the whole
fault. **Read the order's own status rather than assuming it.** Normally it
is still `AwaitingPayment` with the card authorised, which is why that wait
escalates rather than compensating when its ten minutes run out. If
it is already `Packed`, or `Confirmed` with the packing step on, the command
committed and it is the acknowledgement that went missing — a different
incident, and [`order-review.md`](order-review.md)'s `not_confirmed` procedure
branches on exactly that.

## Manual compensation

**Last resort, and only with the order read first.** The saga sends commands to
`ordering-commands` (§9.4); the honest way to unstick one is to publish the
event it is waiting for, or the timeout it missed, rather than editing the state
row. Editing `CurrentState` directly leaves the scheduled messages armed and the
aggregate unaware, and produces a saga that is inconsistent with its own order.

**Most of these transitions have no HTTP route, and reaching for one is how an
incident stalls.** `Ordering.Api` places an order, `POST /api/v1/orders`,
cancels one, `POST /api/v1/orders/{id}/cancel`, and packs a confirmed one
through the packing workspace
([E.6.16](../backend-architecture/appendix-e-reference-domain.md#e616-the-packing-workspace)),
and no more. `ConfirmOrder`, `MarkOrderShipped` and
`FlagOrderForReview` are **broker-only** — the saga sends them to
`ordering-commands`, and that endpoint is their only ingress.

| To do this | Use |
|---|---|
| Cancel the order | The API's cancel endpoint — the domain rules run, and §11.4's ownership check applies |
| Pack a confirmed order, with the packing step on | The packing workspace's claim and then its `packed` route, as a holder of `orders:fulfil` |
| Confirm, ship, or flag for review | Publish the command to `ordering-commands`; there is no route |
| Advance the saga past a wait | Publish the *event* it is waiting for, not a command |

Whichever ingress, it goes through the domain rather than around it — §5's
`Order` refuses transitions that do not make sense, and that refusal is a
feature here.

**`AwaitingConfirmation` is where that last row bites hardest, so do not take
it literally there.** The event it waits for is `OrderConfirmed`, and
publishing one by hand would be stating a fact the aggregate has not stated —
the order would still be `AwaitingPayment`, the saga would move to `Confirmed`,
and the customer would be told of a confirmation the order never made.
Redeliver the `ConfirmOrder` instead and let the aggregate publish its own
acknowledgement.
The distinction the table draws is between commands and events; the rule under
it is that you may replay a message, never invent one.

**`Compensating` is where one event may not be enough**, because it is waiting
on two halves rather than one. Publishing the `StockReleased` it is missing
sends the `CancelOrder` and settles the stock half — and if Payments still
owes a verdict the instance stays, until that verdict arrives or the payment
wait expires. That is the machine working rather than a second fault. Read
`PaymentVerdictOutstanding` before publishing anything else, and never invent
a `PaymentAuthorised` to clear it: that states money moved, and Payments'
answer is the only thing entitled to say so.

**An instance with `CancellationObserved = 1` is waiting for a message that
was already published**, which narrows where to look before anything is
published by hand. Inventory released, so the `OrderCancelled` left Ordering's
outbox and reached the broker — what has not happened is this endpoint
consuming its own copy. Check `ordering-fulfilment-saga`'s depth and its
`_skipped` and `_error` queues ([`skipped-queue.md`](skipped-queue.md),
[`error-queue.md`](error-queue.md)): the message is usually parked rather than
lost, and getting it delivered is the whole recovery. Composing a fresh one is
the invention this section forbids — and one carrying an `Origin` of `user`
against an instance that has since finalised is exactly the arrival §9.6 now
faults, so it costs a page as well as a lie.

**`PaymentAuthorised` and `OrderCancelled` now FAULT when they find no
instance, and replaying either against a finalised saga pages someone.**
`PaymentAuthorised` is answered `OnMissingInstance(m => m.Fault())`, because
Payments produces it and it can therefore never be Ordering's own echo
arriving after the workflow ended — an authorisation with no instance means
money moved on an order this saga cancelled. `OrderCancelled` is answered by a
branch rather than by a default
([#123](https://github.com/alexander-shamray/blueprint-backend/issues/123)):
an `Origin` of `workflow` — the saga's own echo, or a picking service's
cancellation
([ADR-394](../backend-architecture/adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md))
— is discarded, and so is an
absent `Origin`, which is a rolling deploy publishing from before the field
existed. **Every other origin faults**, and `user` is the one that matters: a
cancellation somebody asked for, arriving at a saga that is not there. Both
land in the error queue [§13.6](../backend-architecture/13-observability.md)
pages on, with the message retained, and
[`error-queue.md`](error-queue.md) works them.

**`ShipmentDispatched` is applied when it finds no instance**: the saga's
endpoint sends the `MarkOrderShipped` the instance would have sent, so a
despatch replayed or arriving after a timeout ended the saga still ships its
order, and one for an order already shipped is refused as a domain rejection
([ADR-401](../backend-architecture/adr/ADR-401-a-despatch-that-finds-no-saga-still-ships-its-order-3004.md)).
One for a cancelled order raises `cancelled_after_confirmation`, so a replay can
put a row in [`order-review.md`](order-review.md)'s queue
([ADR-437](../backend-architecture/adr/ADR-437-a-despatch-of-a-cancelled-order-is-a-review-3041-amending-adr-401.md)).

**The rest of the machine's events are still consumed cleanly when nothing
correlates**, on MassTransit's default — `StockReleased` included, which
[ADR-024](../backend-architecture/adr/ADR-024-a-release-answers-for-the-order-not-for-the-reservation.md)
makes answerable for every release. An earlier version of this
paragraph named `OrderCancelled` among them, and cited its registration as
where that default was written down. That registration now decides instead of
restating, so the sentence had to change with it.

Record every manual action against the `OrderId`. The next person to read this
order will find a state machine that moved without a message, and the only
explanation will be whatever you wrote down.
