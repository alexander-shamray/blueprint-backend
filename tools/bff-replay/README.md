# bff-replay

ADR-051's rebuild for the BFF's order projection. It sends each event
`bff-order-events`, `bff-packing-events`, `bff-amendment-events` or
`bff-receipt-events` binds to the queue that binds it, from the only place a
delivered event still exists: its publisher's outbox. The second carries
`OrderPacked` alone
([ADR-329](../../docs/backend-architecture/adr/ADR-329-the-buyers-order-detail-shows-what-was-ordered-the-unit-the-amount-to-authorise-and-when-it-was-packed-2488.md)),
the third a proposed amendment and its ends
([ADR-335](../../docs/backend-architecture/adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md))
beside a held price's four events, its extension, its new price's proposal and
end, and the re-pricing
([ADR-416](../../docs/backend-architecture/adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)),
and the fourth `ReceiptIssued`
([ADR-366](../../docs/backend-architecture/adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)).

## What it can restore, and what it cannot

**A replay reaches back one outbox window and no further.** RabbitMQ keeps
nothing a consumer has acknowledged, so the last copy of a delivered event is
its publisher's processed outbox row, kept for `RetentionPolicy.OutboxWindow`
([§9.4](../../docs/backend-architecture/09-messaging.md)). An order whose
every event is older than that window, which every service registers as one
`new RetentionPolicy()`, is not restored by any run of this tool: after
`--reset` it is simply absent from the buyer's history. Recovering that is the
BFF database's backup, not this.

So, in order of preference:

1. **Repair** — run with no argument. Every row in the window whose message
   the BFF's inbox has not recorded is sent, and fills what the projection
   never received; a row it has recorded is left unsent, since the inbox
   would only drop it, and the report counts it instead. A row
   processed after the run began is live traffic and is not sent either. A row
   whose inbox entry retention has purged is sent again, harmlessly, as the
   projection's writes are set-once or take only a fact of a higher rank
   ([§10.7](../../docs/backend-architecture/10-api-gateway.md)). Nothing is
   deleted. This is the answer to a gap: an order stuck as unattributed, a
   missing despatch.
2. **Rebuild** — run with `--reset`. The projection's order rows, their lines
   and the four queues' inbox rows are deleted in one transaction, then the
   window is replayed. This is the answer to a projection that is *wrong*, not
   one that is incomplete, and it costs every order older than the window.
3. **Restore** — when what is wrong is older than the window, restore the
   BFF's database instead.

**A rebuild skips an erased subject.** An outbox row inside the window still
names a customer whose data was erased, so the tool sends it as it sends any
other; the BFF's consumer then writes the order and, finding the customer in
`bff.PersonalDataErasures`, deletes it again
([ADR-097](../../docs/backend-architecture/adr/ADR-097-a-holder-that-writes-from-a-feed-asks-its-own-erasure-rows-after-it-writes.md)).
`--reset` leaves that table and `bff.ErasedOrders` alone, and the tool itself
needs no list of erased subjects. An order the customer placed after their own
erasure is dropped too, and so are the shipment and payment events that name
only its id, which the second table answers
([ADR-098](../../docs/backend-architecture/adr/ADR-098-the-bff-remembers-the-id-of-an-order-it-erased.md)).

**`--reset` keeps `bff.Products` and `bff.ProductNames`.** A product's
names arrive with its publication and its renames, usually long before any
outbox window, so deleting them would blank every product Catalog's window no
longer holds. The tool replays `ProductPublished` and never `ProductRenamed`,
which binds a queue of its own; a rename the BFF missed comes back from
Catalog's republish
([ADR-305](../../docs/backend-architecture/adr/ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)).
When the names themselves are wrong, delete from `bff.Products` by hand
before the run, which takes each product's locales with it, knowing that only
products Catalog has published within its window come back.

## What it needs

Seven connections, read from its environment. It refuses to start with any of
the first six missing — every missing key named in one message — and without the
seventh, which a deployment that issues no receipts has not got, it replays the
rest and says which publisher it did not read:

| Key | What it is |
|---|---|
| `ConnectionStrings__Bff` | The BFF's runtime login ([§7.1](../../docs/backend-architecture/07-persistence.md)), which may delete the projection's rows |
| `ConnectionStrings__RabbitMq` | The BFF's own broker account, `bff-svc` — in a cluster, the value of the Secret the BFF's chart names for its broker |
| `ConnectionStrings__CatalogOutbox` | A login that can read `catalog.OutboxMessages` |
| `ConnectionStrings__OrderingOutbox` | A login that can read `ordering.OutboxMessages` |
| `ConnectionStrings__PaymentsOutbox` | A login that can read `payments.OutboxMessages` |
| `ConnectionStrings__ShippingOutbox` | A login that can read `shipping.OutboxMessages` |
| `ConnectionStrings__ReceiptsOutbox` | A login that can read `receipts.OutboxMessages`; optional |

**The broker account is the BFF's on purpose.** `bff-svc`'s grant writes the
BFF's own `bff-` exchanges and no `Common.Contracts` exchange
([ADR-036](../../docs/backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)),
so the one mistake that would hurt — publishing a replayed event to its
contract's exchange, which redelivers it to every other consumer — is refused
by the broker, whatever the tool does. Do not run it under a wider account.

**The publishers' logins should read and nothing else.** The tool only ever
selects from the publishers' outbox tables, but a service's own runtime login
can write them; mint a login with `SELECT` on the one table for the run, and
drop it afterwards.

Against the local Compose stack, the values are the ones
`deploy/compose/services/web-bff.yml` and each service's own unit give their
hosts, with the container names replaced by `localhost` and the ports
Compose publishes.

## Running it

From the repository root, with those keys set:

```bash
dotnet run --project tools/bff-replay            # repair
dotnet run --project tools/bff-replay -- --reset # rebuild
```

A repair need not wait for any queue to drain: an event still queued
was processed before the run began but not yet handled, so it is sent again,
and whichever copy arrives second the inbox drops as a duplicate.

The BFF must be running for a repair: the tool only sends, and the BFF's own
consumers apply what it sends, through the same handlers and the same inbox as
live traffic. Live events arriving during a repair are harmless — the
projection overwrites an order's fact only with a higher revision of it or a
later receipt, and a product's name only with a later publication or rename
([E.6.10](../../docs/backend-architecture/appendix-e-reference-domain.md#e610-the-buyers-order-read)) — so a repair
needs no maintenance window.

**`--reset` needs the BFF's consumption stopped.** Scale the `web-bff`
deployment to zero (or stop its Compose service) before the run, because the
handler's write and the inbox row commit separately
([§9.5](../../docs/backend-architecture/09-messaging.md)), so a message
handled just before the reset whose inbox row lands just after it loses its
facts for good: the replay is then dropped as a duplicate.

A replay records each event's delivery lag as the time since its
`OccurredAt`, so replaying days-old events will likely raise `DeliveryLagHigh`
for `Web.Bff`, and a repair that applies events can too; the alert is the
replay's, not a fault.

An event still waiting on any queue when the BFF was scaled to zero,
or processed after that but before the run's cutoff, is sent twice: the live
copy is applied on resume, and the inbox drops whichever copy arrives second.
A dropped duplicate is consumed rather than parked, so nothing reaches
a `_skipped` queue and there is nothing to purge; a message that does
park there is one the queue binds no consumer for, and
[`skipped-queue.md`](../../docs/runbooks/skipped-queue.md) is its runbook.

**A reset re-stamps the order list's sort key.** Each row's `FirstSeenAt` is
the time its first event reached the projection, so after a reset it is the
replay's arrival time: the list `GET /v1/orders` returns is then roughly in the
events' own order rather than the order the BFF first saw them in. A cursor
a client held from before the reset points earlier than every re-stamped row,
so it reads an empty last page; the client has to start again from the first.

The BFF is each queue's only consumer, so the replayed events wait there
until it is back. When the run has finished, resume the BFF, then watch the
four queues' depths fall to zero — the broker's own view, the depth
`QueueBacklogGrowing` alerts on — and trust the projection only once they
have.

Before it deletes or sends anything it opens the BFF's database and every
outbox it has a key for and waits for the broker to answer, so an unreachable
connection stops a repair or a `--reset` with the projection untouched.

**A rename in flight is refused for a reset and reported for a repair.** The
tool resolves names from the contracts alone, so a row stored under a type's
name from before a rename ([§9.4](../../docs/backend-architecture/09-messaging.md))
is one it cannot select or send. Before anything is deleted it reads every
name the window's rows carry; a name the contracts do not carry stops a
`--reset` and names the publisher, the name and the row count. The tool
cannot tell whether such a name was an event it replays, so a retired contract
version (§9.2) stops a reset as a rename does, and for the same reason: the
reset could delete facts the replay cannot resend. A repair deletes nothing,
so it runs and prints the same names as not replayed. The refusal lifts when
retention purges the rows; a rebuild wanted sooner is the BFF database's
backup, restored.

## Reading what it prints

One line per publisher as it finishes — how many events it sent, and the
`OccurredAt` of the oldest. **That oldest instant is the window the rebuild
actually reached**: an order placed before the oldest of those lines is
outside it. Then a count per event type, and, for a repair, the number of
rows it left unsent because the inbox had handled them.

| Exit | Meaning |
|---|---|
| 0 | The window was sent |
| 2 | Refused before anything was opened: a bad argument or a missing key |
| any other | The run failed part-way, and the lines above say which publishers finished. A repair can be run again as it is. For a `--reset`, look for the `Reset:` line: without it nothing was deleted, so fix the cause and run again; with it the projection is partial, and `--reset` run again completes it, unless the same failure repeats, in which case restore the BFF's database instead |

## What it does not do

- It never writes to a publisher's database and never sends to a
  contract's exchange.
- It sends no unprocessed row: those are still the publisher's dispatcher's,
  and reach the queue that way.
- It sends nothing outside ADR-051's events, whatever else the outboxes hold.
- It is not built into an image. It runs where an operator can reach those
  connections, and its suite is the BFF's, because the proof that it works is
  the BFF's own consumers rebuilding the projection they built the first time.
