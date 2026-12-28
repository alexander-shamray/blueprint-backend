# ADR-370 — Exchange sends each packed sale to the ERP in its location's lane and settles what the figures count (#2499), amending ADR-332, ADR-367 and ADR-368

**Decision.** Exchange consumes `OrderPacked`, `OrderCancelled` and
`ShipmentDelivered`, on `exchange-events`, and keeps of an order what
[ADR-367](ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md)'s
document says of a sale. A consumer writes that down and calls nobody. A second
worker in the same host, `ExportWorker`, does the rest in passes:

1. **It writes the documents** of each packed order, one for each location the
   order was filled from whose stock source Inventory says is `External`. The
   charges go on the first of them. A document's content is fixed as it is
   written.
2. **It sends** what each location owes: its documents by number, and once none
   is left, the statuses of the accepted ones as they happened, `delivered` and
   `cancelled`. A status older than the last one answered is not sent.

**A sale lane** is one row a location, `exchange.SaleLanes`. It holds the last
number given, the last the figures counted, the turn to send, which one host
holds under a lease, and the backoff. The next number is one past the greater of
the first two. A failure of any kind moves nothing and doubles the lane's wait,
from `SaleTurns.BackoffBaseSeconds`, so a location's later documents wait for
the one before them and no other location's do. The connector's circuit breaker
is a location's too, `ErpHop.CircuitOf`.

**A refusal**, a `422` or a `409`, ends the document and the lane goes on. A
document with a product the ERP has no identifier for is refused here and never
sent. A person holding `exchange:admin` reads the refused ones at `GET
/v1/exchange/documents`, and for each either:

- resends it, `POST /v1/exchange/documents/{id}/resend`, which writes the same
  sale under the location's next number, its products named as they are now;
- closes it, `POST /v1/exchange/documents/{id}/close`, having posted it at the
  ERP by hand.

Both converge
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)).
A refused status leaves its document accepted, and is closed and never resent.

**The settlement** goes with the stock. The last page of a read names to
Inventory each order of an accepted document `documentsThrough` covers, and each
order of a closed one whose close is earlier than the figures' `asOf`. The
documents are marked in the transaction that moves the flow's cursor, so an
order Inventory was not told of is named again.

An order cancelled before its documents are written has none. One cancelled
later has its refused document closed, and its accepted one sent the status.
**Why.** An order's content is final when it is packed, and the goods leave the
shelf then. The consumer asks Inventory nothing because
[ADR-017](ADR-017-one-synchronous-hop.md) forbids it the call, and because an
Inventory that is down would otherwise park a sale in the error queue. A lane a
location, because the protocol orders one location's numbers and nothing across
two: one sender for all would let a shop whose connector fails hold back every
other, and sharing the import's lease would let a slow catalogue hold back the
sales. The number is taken in the transaction that writes the document and held
to its end, so a later number is never committed first. It passes the figures'
own count because a database put back to yesterday would else give a number the
ERP has already posted.

The page's transaction marks the documents of many orders beside the flow it
moves, where [§6.3](../06-cqrs.md) admits one modified aggregate. It is a
statement of its own because one page settles many orders and the mark must
commit with the cursor, and it is safe because `SettledAt` takes part in nothing
a `SaleOrder` decides. ADR-332 settles reservations the same way.

The refused documents have a route of their own, where [the
design](../../superpowers/specs/2026-12-08-erp-exchange-design.md) puts them in
the journal of refusals: a refused record heals by itself at a later read, and a
refused sale waits for a person to choose between two acts.
**Consequences.** `Exchange:Mode` as `Http` is no longer kept from production by
the missing export. `Off` discards the three events, so a deployment that
switches the exchange off for an hour never tells the ERP of what was packed in
it; to pause it, the host is stopped, and the queue keeps the events. For the
same reason a deployment turns the exchange on before it makes a location
`External`.

A location made `External` after an order was packed and before its documents
were written has a document for that order too. A pass ends with its slowest
call, so a location that times out delays the next pass of every other by up to
`ErpHop.TotalRequestTimeout`. A connector that answers `documents` as `false` is
asked again at the backoff's pace, and its location's sales wait. An order whose
product the ERP lacks stays committed at Inventory until a person acts, and so
does one refused. Closing a document that was never posted by hand settles goods
the ERP still counts, which sells them twice, and nothing here can tell.

Nothing deletes an order or a document. They name no customer: the packing's
`CustomerId` is never read, so Exchange stays outside the erasure
([§11.7](../11-identity-authorization.md)), and `docs/personal-data.md` lists
its tables as checked. `exchange.export.call.duration` and the status route are
what an alert will read; until there is one, a sale lane that fails is seen
there and in the log alone.

This amends ADR-332's consequence that no settled order is named, ADR-367's that
nothing sends a document, and ADR-368's that Exchange exchanges no message,
sends no sale and is not for production.

**Amended by
[ADR-423](ADR-423-a-sale-closed-by-hand-is-settled-by-a-read-that-began-after-the-close-3014.md)**:
a closed document is settled only by a read that began after its close by the
platform's clock too, and not by the figures' `asOf` alone.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
