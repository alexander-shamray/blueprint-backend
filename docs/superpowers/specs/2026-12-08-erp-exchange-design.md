# Exchange with an external ERP, stock per location and batches — design

Date: 2026-12-08. Status: draft for the owner's approval. Frozen at write
time; where this document and the blueprint disagree, the blueprint wins,
and the PRs that follow amend the chapters and record the ADRs named in
section 13. It builds on
[`2026-12-04-measured-goods-and-order-amendment-design.md`](2026-12-04-measured-goods-and-order-amendment-design.md),
called *the amendment design* below, and assumes its decimal quantities,
its units and its packed step.

## 1. Intent

A shop that already runs an ERP does not enter its goods twice. The ERP
knows what exists, what it costs and how much of it lies where; the
platform knows what customers ordered and what was packed. Today the
reference domain can be told about a product, a price and a stock level
only by hand, one at a time, and it tells nobody outside about an order.

This design gives the platform one service that exchanges with an ERP
through a neutral protocol: products, prices and stock come in by the
ERP's own identifiers, and packed orders and their later status go out.
It makes stock a quantity at a location, in batches with an expiry, and
says exactly which side owns each number, so that the two systems can be
out of step for minutes without the platform selling what is not there.

The first adopter is the same separate product repository as the
amendment design's. Its ERP receives goods and writes them off, several
of its locations also sell over a counter, and it adds and removes
locations on a running system; those are the owner's stated requirements.
Nothing here names it or its ERP.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. A product carries an external identifier and barcodes, and an import
   finds it by the identifier.
2. Products, prices and stock are imported in bulk, idempotently, with a
   record of every record refused and why.
3. Every field of a product and of a stock level has one owner, the ERP
   or the platform, and an import never overwrites a field the platform
   owns.
4. An imported product is a draft until a person publishes it, and the
   ERP can suspend and resume it.
5. A location is data: created, enabled and disabled on a running system.
6. Stock, reservations and availability are per location. With one
   location, and no ERP, the reference behaves as today.
7. Stock at a location is held in batches with an expiry, and a batch too
   close to its expiry is not sold.
8. A reservation may name the location of each line, so an adopter's
   sourcing step can choose.
9. A packed order is exported once, with what was actually packed, and
   its later status follows it.
10. The platform keeps selling while the ERP is down, says that its stock
    is stale, and converges without a person once the ERP is back.
11. The protocol is an OpenAPI document with a simulator in Compose.

**Non-goals.**

- A connector for any particular ERP. An adopter writes a connector that
  serves the protocol in front of its ERP.
- Goods receipt, write-off and stocktaking in the platform. They happen in
  the ERP.
- Choosing which location fills an order by distance, load or route: the
  adopter's sourcing step. This design gives it the seam and a default.
- Reserving a particular batch for an order.
- Categories, product attributes and names per locale: the next design
  (#2498). It adds members to the product record of section 6.2.
- A price that differs by location, a price list per customer group, and
  a promotion with a validity period. One product has one price.
- Customers, loyalty balances and payments in the exchange.
- Returns after delivery, as in the amendment design.
- Reserving stock in the ERP when an order is placed.

**Anti-goals.**

- Two systems both believe they own the quantity on hand at a location.
- A unit the customer bought is subtracted twice, or not at all, because
  a stock figure and an order crossed on the wire.
- A stock figure that has stopped arriving looks the same as one that has
  not changed.
- An import silently drops a record: every record is applied, unchanged,
  or in the refusal journal.
- The ERP's connector receives a customer's name, address or contact.
- A second service learns the exchange protocol.
- The reference domain behaves differently with the exchange switched off
  than it does today.

## 3. Constraints

- The operating contract, the style guide, exact pins, warnings as errors.
- The amendment design: a quantity is a decimal of at most three places
  in a unit named by a UN/CEFACT Recommendation 20 code; a product's unit
  and step are fixed at publication; an order is amended until it is
  marked packed, and `OrderPacked` carries the final lines. This design
  reopens none of it.
- ADR-067: money is rounded at its currency's exponent, and the wire
  carries minor units where a protocol document says so.
- ADR-058: a write that may be repeated is idempotent by a key or
  convergent, and its endpoint declares which.
- ADR-026: what a consumer must recognise is deployed before the release
  that emits it. §9's contract rules: a new optional member is additive,
  a changed type is a new version.
- `StockLevelChanged` carries a level, never a delta, so that a
  redelivery never double-counts. An external figure is held to the same.
- ADR-074: a product has a seller, and a change is checked against the
  seller who owns it.
- ADR-053 and ADR-055: an outside party that receives data is named in
  the chart, and every outbound hop is registered. §9 budgets it.
- ADR-234 and `docs/protocols/README.md`: how a neutral protocol is
  written down, versioned and keyed.
- Inventory subscribes to nothing of Catalog's and gains no subscription.
- No type, option or document names a country, an ERP or a vendor.

## 4. Approaches

The owner chose in each of 4.1 to 4.6. Section 4.7 is the author's call.

### 4.1 Who owns the quantity on hand

1. **The ERP (chosen).** Receipt and write-off happen there. It sends the
   quantity on hand, whole, never a movement. The platform owns
   reservations and the sales the ERP has not yet posted. Costs an exact
   rule for which sales a given figure already includes (section 5.4).
2. **The platform.** The ERP receives movements and sends no stock.
   Reconciliation is simpler, but the platform needs receipt, write-off
   and stocktaking, none of which it has.
3. **Both, by movements.** The ERP sends receipts and write-offs as
   deltas. Nothing lags, but one lost movement is an error that never
   corrects itself, where a whole figure corrects the one before it.

### 4.2 Who calls whom

1. **The platform calls the connector (chosen).** A worker pulls changes
   since a cursor and pushes documents. Payments already reaches its
   provider this way, by an outbound adapter, a protocol document and a
   simulator, and Shipping its carrier by an adapter and a simulator. An
   outage is a failed call, so
   staleness is known at once, and a full exchange is the same request
   without a cursor. Costs freshness: stock is as old as the polling
   interval.
2. **The connector calls the platform.** Changes arrive at once. The
   platform gains its first machine-to-machine entry for an outside
   party, and a silent source is indistinguishable from an unchanged one
   without a heartbeat.
3. **Mixed.** Imports pushed in, documents pushed out: two mechanisms and
   both costs.

A later, optional poke — the connector asking to be polled now — fits
approach 1 without changing the protocol's flows. It is not designed here.

### 4.3 How far the platform knows batches

1. **Not at all.** One number per location and product; the ERP leaves
   expired goods out. Nothing for a sourcing step to weigh, and an order
   does not record which batch was sold.
2. **Batches are part of stock, a reservation names none (chosen).**
   Stock arrives per location, product and batch with an expiry. A batch
   closer to its expiry than the product's margin does not count as
   available. A reservation is still for a product at a location. Whoever
   packs records the batch actually taken, and the export carries it.
3. **A reservation names a batch.** Exact, but the shelf and the ledger
   disagree daily, and each disagreement becomes an amendment.

### 4.4 Who owns a product's fields

1. **The ERP owns the record, a person publishes (chosen).** An import
   creates a draft. The ERP owns the external identifier, the barcodes,
   the unit, the accounting name and the price, and updates only those.
   The display name, the image and everything a later design adds for
   the shop window are the platform's. The ERP's "not for sale" suspends
   a product reversibly. Costs two new states of a product.
2. **The ERP owns everything.** An imported product is on sale at once
   under its accounting name and with no image, and any edit made in the
   platform is overwritten by the next exchange.
3. **Products are created by hand** with the external identifier typed
   in, and the import only matches. Every product is entered twice.

### 4.5 When the ERP learns of an order

1. **Once, when it is packed (chosen).** The document is a finished sale:
   actual quantities, weights and batches. Only status follows it. An
   order cancelled before packing never reaches the ERP. Reconciliation
   is by a document number per location (section 5.4). Costs a window:
   between checkout and packing the ERP does not know of the reservation,
   so a counter sale can take the goods and the packer substitutes.
2. **Twice: a reservation at confirmation and a sale at packing.** The
   counter sees the reservation. Twice the traffic, the ERP must support
   reservations and their cancellation, and every amendment by a packer
   becomes an amendment over there.
3. **Only delivered orders, in periods.** Stock is wrong by everything in
   transit and the document number no longer reconciles within a day.

### 4.6 Where the exchange lives

1. **One service that calls the owners directly (chosen).** A new
   service, Exchange, is the only one that knows the protocol. It pulls a
   page from the connector and hands it to Catalog or Inventory in one
   batch call, service to service, as the BFF and Shipping's worker
   already call their neighbours. The answer carries every refusal with
   its reason. Orders reach it from the bus and leave from its own queue.
   One protocol client, one place for cursors, the refusal journal, the
   alerts and the runbook; a deployment with no ERP does not run it; and
   the batch imports are neutral, so a file loader could call them.
   Costs one more service to deploy.
2. **A worker in each service.** No new service and every import a local
   transaction, but three clients of one protocol, three sets of cursors,
   three journals, three alerts, and "the product before its stock"
   agreed across services.
3. **One service that sends commands over the bus.** A location's stock
   is thousands of messages or one very large one, and a refusal's reason
   returns as a separate event, so the journal is assembled late.

### 4.7 Who owns the list of locations (the author's call)

The platform. A person creates and disables a location in Inventory and
gives it the code the ERP knows it by. The alternative — locations
arriving by import — would let an ERP's every storage bin appear on a
running shop. A location in the platform is an identifier, a code, a
name and three settings; its address, delivery zone and hours belong to
the adopter's service that needs them.

## 5. The model

### 5.1 The product

`Product` gains:

| Member | Owner | Rule |
|---|---|---|
| `ExternalId` | Source | Up to 64 characters, unique within a seller, never changed once set |
| `Barcodes` | Source | A set of up to 20 strings of up to 64 characters; one barcode names at most one product of a seller that is not withdrawn |
| `AccountingName` | Source | The ERP's name; never shown to a customer |
| `Unit` | Source | The amendment design's code; fixed at publication |
| `Price` | Source | Absent on a draft until a price arrives; the currency is fixed at publication, as today |
| `SuspendedBySource` | Source | The ERP says the product is not for sale, or has deleted it |
| `Name`, `ThumbnailUrl` | Platform | `Name` starts as a copy of the accounting name and is then the platform's |
| `QuantityStep`, `QuantityTolerance` | Platform | The amendment design's; defaults until a person sets them, fixed at publication |
| `MinimumRemainingShelfLife` | Platform | Whole days, default zero: section 5.3's margin |
| `SuspendedByOperator` | Platform | A person takes the product off sale |

*Source* means the ERP for a product that has an external identifier and
the platform's own endpoints for one that has none. A product with an
external identifier is **bound**: `ChangePrice` and any hand edit of a
source-owned member is refused with a reason that names the owner. A
person may set the external identifier of a product created by hand,
once, which binds it.

A product's status becomes:

```text
            publish                  withdraw
  Draft ------------> Published ---------------> Withdrawn (final)
    |                  |     ^                       ^
    |                  | suspended by source         |
    |                  | or by operator, each        |
    |                  | lifted by its own side      |
    +----------------- withdraw ---------------------+
```

- **Draft** is new. A draft is visible only to its seller's writers. It
  raises no integration event and is in no customer read.
- **Publish** needs a price, a name, and a unit and step the amendment
  design accepts. It raises `ProductPublished` as today, which gains the
  optional external identifier and barcodes. A later change to either on
  a published product raises `ProductIdentifiersChanged` with both,
  whole. `POST /v1/catalog/products`
  keeps creating a published product in one step for a product that is
  not bound.
- **Suspension** is two independent flags, so that neither side lifts the
  other's. A product is purchasable when it is published and neither is
  set. The change raises `ProductSuspended` or `ProductResumed`, each
  once per change of the combined answer. Ordering's price projection
  gains a suspended mark of its own, set and lifted by those two events
  and by nothing else: a price that arrives for a suspended product is
  stored and does not make it orderable, unlike the projection's
  discontinued mark, which a later price overrides today. A suspended
  product is refused for a new order; an order already placed is
  untouched.
- **Withdrawal** stays final and is a person's act. No import withdraws:
  a product the ERP reports deleted is suspended by source.

An import that would change the unit of a published product, or the
currency of its price, is refused and journalled: the amendment design
and today's rule both fix them at publication.

Imported products belong to the seller Exchange is configured with,
`Exchange:Seller`, which is required whenever `Exchange:Mode` is `Http`:
no caller may act on a product that has no seller, so a draft without one
could never be published.

### 5.2 Locations

`Location` is a new aggregate in Inventory:

| Member | Meaning |
|---|---|
| `Id` | The platform's identifier, the one contracts carry |
| `Code` | The code the ERP knows it by; unique, up to 64 characters |
| `Name` | For a person |
| `Enabled` | A disabled location's stock counts towards no availability and takes no new reservation; reservations it holds run their course |
| `StockSource` | `Local` or `External`: who owns its quantity on hand |
| `Rank` | The order in which the default allocation tries locations |
| `StockAsOf` | When its stock was last confirmed by a successful import |

- Routes under `inventory:admin`: create, rename, re-rank, enable,
  disable, and change the stock source. A location is never deleted; it
  is disabled.
- The migration creates one location, `Local` and enabled, and moves
  every existing stock row and reservation to it. A deployment that
  changes nothing has one location and today's behaviour.
- `PUT /v1/inventory/stock/{productId}` stays and gains an optional
  location, required once there is more than one. It is refused for an
  `External` location: its figure has another owner.
- The stock source changes only on a location that is disabled and has
  no reservation line that is neither released nor settled (section
  5.4). So no commitment ever crosses from one rule to the other. The
  change clears `StockAsOf`.
- Inventory refuses to enable an `External` location whose `StockAsOf`
  is absent or older than `Inventory:Stock:EnableMaxAge` (default ten
  minutes), so a location never starts counting figures nobody has
  confirmed.
- Enabling or disabling a location recomputes the availability of every
  product it holds and raises `StockLevelChanged` for each.

### 5.3 Stock, batches and availability

A stock row is keyed by location, product and batch code. The batch code
is empty for stock that has no batch, which is all stock at a `Local`
location set by hand. A row holds `OnHand`, `Expiry` (absent for goods
that do not expire) and `SellableUntil`.

For a product at a location:

- **Sellable on hand** is the sum of `OnHand` over rows whose
  `SellableUntil` is absent or later than now.
- **Committed** is the sum of the quantities of reservation lines at the
  location that are neither released nor settled. At a `Local` location
  a line settles when it is fulfilled; at an `External` one, by section
  5.4.
- **Available** is sellable on hand less committed, and never below zero.

The product's availability, the figure `StockLevelChanged` and Catalog's
copy carry today, is the sum of available over enabled locations.

- `Expiry` is an instant: the last moment the goods may be sold. The
  connector, which knows the location's time zone and whether a printed
  date is inclusive, supplies it; the platform interprets no dates.
- `SellableUntil` is the expiry less the product's
  `MinimumRemainingShelfLife` in days of twenty-four hours, computed by
  the caller of the stock import (section 5.5) and stored, because
  Inventory does not know products. A changed margin reaches stored rows
  with the batch's next record or the next full exchange.
- Availability moves with the clock when a batch passes its
  `SellableUntil`. A sweep, hosted in Inventory's API beside its
  consumers and leased so that one replica runs it, at
  `Inventory:Stock:ExpirySweepInterval` (default fifteen minutes),
  republishes the level of every product a batch of which has passed
  since the last sweep. Reads compute against now and need no sweep.
- At a `Local` location fulfilment lowers `OnHand` as today, from the
  earliest-expiring row that is still sellable first. Inventory does not
  learn which batch was packed.
- At an `External` location nothing in the platform changes `OnHand` but
  an import.

### 5.4 Which sales a stock figure includes

The ERP's figure for a location lags the platform by the documents it has
not posted. The rule that keeps one unit from being counted twice or not
at all:

- Exchange numbers the documents of an `External` location upwards and
  sends them in that order (section 5.7). A number is used once: a
  document sent again is a new document with the location's next number,
  and the old number is void.
- Every stock answer for a location carries `documentsThrough`: the
  highest number N such that the figures reflect every document of that
  location numbered N or below that the connector accepted. Numbers it
  refused or never received do not hold N back. The connector owes that
  number; a connector that cannot state it does not offer the stock flow.
- A document is **settled** when the connector accepted it and its number
  is at or below `documentsThrough`, or when a person has closed it
  (section 5.8) and a figure read after the close has arrived. A refused
  document that
  is still open, and one Exchange never sent, is settled by neither a
  later figure nor a later number.
- All of this concerns `External` locations only. At a `Local` location
  fulfilment lowers `OnHand` and ends the commitment in one step, as
  today, and no document is written.
- A reservation's lines at a location stay in *committed* from the moment
  they are reserved until the order is released or the document for that
  order and location is settled. Fulfilment does not end it.
- Exchange hands Inventory the newly settled orders in the same call as
  the stock figures that settle them, and Inventory applies both in one
  transaction (section 5.5). A document a person closed settles the
  same way, with the first figure for its location whose `asOf` is later
  than the close: an earlier one may predate what the person posted at
  the source.
- A location is made `External` only where Exchange runs. Exchange polls
  every `External` location, enabled or not, so a disabled one's
  commitments still end and its figures are current when it is enabled;
  they count towards no availability meanwhile.

So the platform subtracts exactly the sales the figure does not yet
include: before the ERP posts a document its goods are committed; after,
they are gone from `OnHand` and from committed together.

An order released after its document was sent — cancelled after packing —
leaves committed at once. If the ERP had already posted the sale, the
platform under-reports the goods until the ERP posts the cancellation and
the next figure arrives. That direction is safe.

### 5.5 The stock import

`POST /v1/inventory/imports/stock`, behind a new permission
`inventory:import`, convergent (ADR-058). One call is one location and
one transaction:

| Member | Meaning |
|---|---|
| `LocationId` | Refused whole if unknown or `Local`; a disabled location is accepted |
| `Kind` | `Changes` or `Snapshot` |
| `ReadId`, `Last` | Which read of the connector this page belongs to, and whether it is the final page |
| `Records` | Up to 1 000 of: product id, batch code, quantity on hand, expiry, sellable-until |
| `SettledOrderIds` | Orders whose document for this location is now settled; on the final page only |
| `AsOf` | The moment the connector read the figures; on the final page only |

- A record is absolute: it sets the row. A repeat changes nothing.
- A read of either kind may span pages, and settles and moves
  `StockAsOf` only with its final page. A row lowered on an earlier page
  while its sale is still committed under-reports, which is safe; the
  other order would show a sold unit as available.
- **Snapshot.** Each row a snapshot writes is stamped with its read id.
  The
  final page sets `OnHand` to zero on every row of the location that does
  not carry the id, in the transaction that settles. An unfinished
  snapshot zeroes and settles nothing. Exchange pulls no changes for a
  location while its snapshot runs, and resumes from the cursor the
  snapshot's final page returns.
- A record is refused, alone, with a reason code, for a negative
  quantity, a quantity finer than three places, or a batch code over 64
  characters. The answer lists every refused record; the rest apply.
- A quantity below what is committed is **accepted**. It is the shelf's
  truth; available is zero and the shortfall is counted in the amendment
  design's discrepancy metric with the location. This differs on purpose
  from the hand route, which refuses a figure below reserved because a
  person can be asked to look again.
- `StockAsOf` becomes `AsOf` when the call succeeds, with no records too:
  "nothing changed" is a confirmation.
- A level that changed raises `StockLevelChanged`.

### 5.6 Reserving at a location

- `ReserveStock`'s line gains an optional `LocationId`. A product still
  appears once among an order's lines at placement (ADR-045), so it is
  reserved at one location: an order may span locations, a product may
  not.
- A line that names a location is reserved there or the reservation
  fails; Inventory does not look elsewhere.
- Lines that name none take the **default allocation**: the first enabled
  location, by `Rank`, at which every unnamed line is available in full.
  There is no split across locations by default; a split is something a
  sourcing step asks for by naming locations. With one location this is
  today's check.
- `StockReserved` gains the lines with the location each was reserved
  at, by product.
- An order line in Ordering gains an optional `LocationId`, opaque to
  Ordering. `PlaceOrder` may carry it per line, which is the seam for an
  adopter's sourcing step. The saga passes what the order has on
  `ReserveStock` and records what `StockReserved` answers on the order's
  lines, so from confirmation on every line has a location.
- A line an amendment creates takes the location of the line it replaces.
  An addition takes the order's location where the order has one, and
  must name one where the order spans several. `OrderAmended` and
  `OrderPacked` lines carry the location, and Inventory's amendment
  consumer moves quantities at that location.
- An order line gains optional `Batches`: pairs of batch code and
  quantity saying what the packer took, summing to at most the line's
  quantity. They are set by a call of their own in the packing workspace,
  `PUT /v1/packing/orders/{id}/lines/{lineId}/batches`, convergent, under
  the claim and until the order is packed. It is not an amendment: it
  moves no quantity, has no revision and raises nothing. `OrderPacked`
  alone carries the batches.
- The packer's client reads a batch from a scanned code that carries one
  and sends nothing otherwise; the platform offers no list of batches to
  choose from. For a quantity with no batch the export says none and the
  ERP allocates by its own rule.
- Ordering's price projection gains a product's barcodes, and the packing
  workspace's product search matches a barcode exactly, so a scan finds
  the line.

### 5.7 The Exchange service

A new service on the scaffold: `Exchange.Api`, `Exchange.Worker`, its own
database. It owns the protocol client, the cursors, the map from external
identifier to product id, the refusal journal and the document queue. It
owns no product, price, stock figure or order.

`Exchange:Mode` is `Off` (the default: the worker idles and the consumers
discard) or `Http` with a base address and a key. A deployment with no
ERP need not run the service at all.

**Import.** The worker runs three flows, in this order within a cycle so
that a new product exists before its price and its stock arrive:

| Flow | Pulled | Handed to | Default interval |
|---|---|---|---|
| Products | Changed since the cursor | `POST /v1/catalog/imports/products` | 5 minutes |
| Prices | Changed since the cursor | `POST /v1/catalog/imports/prices` | 5 minutes |
| Stock | Changed since the cursor, per `External` location, enabled or not | Section 5.5's import | 1 minute |

- A cursor is the connector's opaque token, kept per flow and, for stock,
  per location. It advances when the page has been handed over and
  answered, refusals included: a record the owner refused is journalled,
  not retried in place, so one bad record never stops a flow.
- **A full exchange** is each flow from no cursor; for stock it is a
  snapshot. It runs on `Exchange:Full:Schedule` (default nightly), on a
  person's request, after an outage longer than
  `Exchange:Full:AfterOutage` (default fifteen minutes), and for a
  location whenever Inventory's location read, which Exchange takes
  every cycle, shows it `External` with no `StockAsOf`; a change of
  stock source clears `StockAsOf`, so each time a location becomes
  `External` its first read is a snapshot. It re-presents every
  record, which is how a refusal whose cause was fixed heals and how a
  changed shelf-life margin reaches every batch.
- Catalog's two imports are behind a new permission `catalog:import`,
  convergent, up to 500 records a call, and answer per record: created,
  updated, unchanged, or refused with a reason code. The answer for a
  product also carries its id and its `MinimumRemainingShelfLife`, from
  which Exchange keeps its map. A stock or price record whose product is
  not in the map is looked up once through a read on the same permission
  and, if still unknown, journalled as refused.
- Exchange refuses a stock record itself, before the call, for an unknown
  product; Inventory never sees an external identifier.

**The refusal journal.** One row per flow and external key — a product's
identifier, a product and currency, a location with product and batch, a
document — with the reason code, the owner's message, first and last
seen and a count. A row closes when the same key is later accepted. It is
read at `GET /v1/exchange/refusals`.

**Export.** Exchange consumes `OrderPacked`, `OrderCancelled` and
`ShipmentDelivered`, each once (the inbox).

- On `OrderPacked` it writes one **document** per `External` location
  among the order's lines with a quantity above zero, each with the next
  number of its location, in the transaction that records the message.
  It learns a location's source from Inventory's location read. Exporting
  the sales of a `Local` location is not designed here.
- A sender per location sends documents in number order. A failure that
  is not an answer — a timeout, a 5xx, an open circuit — is retried with
  backoff and holds that location's later documents. A refusal is an
  answer: the document is marked refused, journalled, and the sender
  moves on.
- `ShipmentDelivered` and `OrderCancelled` become a **status** of every
  document of the order, sent after the document and in the order they
  happened. An order with no document — cancelled before it was packed —
  sends nothing.
- Nothing orders two deliveries, so a cancellation can reach Exchange
  before the order's `OrderPacked`. Exchange records every cancellation
  by order, and an `OrderPacked` for an order it has recorded as
  cancelled writes no document.
- With the amendment design's packing step off, `OrderPacked` is raised
  at confirmation, so the document goes then.

**People.** Behind a new permission `exchange:admin`, through the
gateway:

| Route | Does |
|---|---|
| `GET /v1/exchange/status` | Per flow and location: last success, cursor age, circuit state; per location: oldest unsent document, the last number sent and `documentsThrough` |
| `GET /v1/exchange/refusals` | The open journal, by flow |
| `POST /v1/exchange/full` | Ask for a full exchange, of everything or one flow |
| `POST /v1/exchange/documents/{id}/resend` | Send a refused document again, as a new document with the next number. One still being retried is not refused and cannot be resent: the connector may have posted it |
| `POST /v1/exchange/documents/{id}/close` | Declare a refused document dealt with at the source by hand; it settles with the location's first stock figure read after the close |

### 5.8 When the ERP is down or refuses

- **Down.** Pulls fail and are skipped; `StockAsOf` stops moving; the
  platform keeps taking orders against the last figures and its own
  commitments. Documents queue. Nothing is guessed and nothing is zeroed.
- **Back.** The queue drains in order, then a full exchange runs if the
  outage outlasted `Exchange:Full:AfterOutage`.
- **A refused document** stands as unsettled, so its goods stay
  committed: the platform keeps subtracting a sale the ERP has not
  posted. It is an alert, and a person resends it once the cause is fixed
  or closes it. Later documents of the location are not held, and
  `documentsThrough` passing a refused document's number does not settle
  it. The connector refuses, as out of order, a number below one it has
  accepted, unless it is a repeat of that document.
- **A refused import record** is in the journal with its reason and is
  presented again by the next full exchange.

## 6. The protocol

`docs/protocols/erp-exchange-v1.yaml`, beside the payment one and under
the same README rules. The connector serves it; Exchange is its only
client; the key travels as the payment channel's does. Every list is
paged by `after` (the cursor; absent for a full read) and `limit`, and
answers items, the next cursor and whether more remain.

### 6.1 Routes

| Route | Answers or takes |
|---|---|
| `GET /v1/capabilities` | Which flows the connector offers (products, prices, stock, documents), its page limit, and the currencies of its prices |
| `GET /v1/products` | Product records |
| `GET /v1/prices` | Price records |
| `GET /v1/locations/{code}/stock` | Stock records changed since the cursor as one consistent read, in pages that all state the same read id, `documentsThrough` and `asOf` |
| `GET /v1/locations/{code}/stock/snapshot` | Every stock record of the location as one consistent read, in pages of one read id that all state the same `documentsThrough` and `asOf`; the final page gives the cursor from which changes continue |
| `PUT /v1/locations/{code}/documents/{number}` | A sale document |
| `PUT /v1/locations/{code}/documents/{number}/status` | The document's latest status |

Both writes are convergent by their path: a repeat with the same body
answers as the first did, and a different body under a number already
taken is refused with 409. A refusal is a 422 with a reason code from a
closed list — unknown product, unknown location, unknown batch, document
out of order, other — and a message for the journal.

### 6.2 Records

- **Product**: external id, accounting name, unit code, barcodes, whether
  it is for sale, whether it is deleted. Design #2498 adds members here.
- **Price**: external id, amount in minor units, currency.
- **Stock**: external id, batch code (may be empty), quantity on hand as
  a decimal string, expiry as an instant with its offset (may be
  absent).
- **Document**: the order's id and its number for a person, the moment it
  was packed, the currency, and lines of external id, quantity, unit
  code, unit price and line amount in minor units, and the batches taken
  with their quantities where known, with the document's total. A
  document with a line whose product has no external identifier is
  refused by Exchange before sending.
- **Status**: `delivered` or `cancelled`, and when.

A document carries the figures Ordering computed and the connector
recomputes none. Where the amounts design's tax, charges and discounts
exist on the order, the document gains them additively; until then it has
lines and a total.

Nothing in a document or a status identifies the customer or the
destination.

## 7. Contracts

Additive, optional members in the version their owner publishes when
this is built:

| Contract | Gains |
|---|---|
| `Catalog.ProductPublished` | `ExternalId`, `Barcodes` |
| `Inventory.ReserveStock` line | `LocationId` |
| `Inventory.StockReserved` | Lines of product, quantity and `LocationId` |
| `Inventory.StockLevelChanged` | `LocationId` and `LocationAvailable`; `QuantityAvailable` stays the product's sum over enabled locations |
| `Ordering.PlaceOrder` line, `OrderPlaced` line | `LocationId` |
| `Ordering.OrderAmended` line | `LocationId` |
| `Ordering.OrderPacked` line | `LocationId`, `Batches` |
| `Ordering.AmendOrder` line | `LocationId`, for an addition |

New:

| Contract | Kind | Carries |
|---|---|---|
| `Catalog.V1.ProductSuspended` | Event | Product id |
| `Catalog.V1.ProductResumed` | Event | Product id |
| `Catalog.V1.ProductIdentifiersChanged` | Event | Product id, external id, barcodes |

One `StockLevelChanged` is raised per location whose figure moved.
Catalog's copy keeps the newest level by the event's time, which today is
one row's stamp. So Inventory keeps one row per product holding the sum
over enabled locations, updated in the transaction that moves any
location's figure or enables or disables a location; its lock orders the
changes to a product and its stamp is the event's time. A consumer that
reads only `QuantityAvailable` is then correct unchanged.

Exchange publishes nothing and sends no command: it calls its neighbours
and consumes three events.

## 8. Persistence

- **Catalog.** `Products` gains the members of section 5.1 and a status;
  existing rows are `Published` with no external identifier. A unique
  index on seller and external identifier where one is set. Barcodes in a
  table of their own with the uniqueness rule of section 5.1. `Price`
  becomes nullable, with a check that a published product has one.
- **Inventory.** `Locations`. `StockItems` is re-keyed by location,
  product and batch code and gains `Expiry`, `SellableUntil` and the
  snapshot stamp. Reservation lines gain the location and a settled
  mark. The committed quantity per location and product is kept where
  today's reserved count is, by the same atomic statements; whether it is
  a stored column or derived is the builder's, provided reserve stays one
  check-and-take statement at the location. A row per product holds the
  sum and its stamp (section 7).
- **Ordering.** `OrderLines` gains a nullable `LocationId` and the line's
  batches. The price projection gains barcodes.
- **Exchange.** Cursors; the identifier map; the refusal journal;
  documents (location, number, order, body, state, attempts, the
  document it replaces) with a unique index on location and number;
  statuses to send; a counter row per location, taken in the transaction
  that writes a document, which is what keeps the numbers in order.

## 9. Races and failure

- **A stock figure against a document in flight.** Section 5.4: the
  figure names the last document it includes, so either order is right.
- **Settlement against fulfilment.** A document can settle before
  Inventory hears of despatch, or after. Committed ends on settlement or
  release, never on fulfilment, so neither order counts the goods twice.
- **Two pages of one flow.** One worker holds a flow's cursor under a
  lease; pages are applied in order, and every import is convergent, so a
  page handed over twice is harmless.
- **A snapshot interrupted.** Nothing is zeroed until its final page; the
  next snapshot has a new id and starts over.
- **A location disabled mid-exchange.** Its documents still go and its
  stock is still pulled; only its availability stops counting.
- **A location enabled on old figures.** Inventory refuses the enable
  (section 5.2).
- **A cancellation delivered before the packing it follows.** Section
  5.7: the recorded cancellation stops the document.
- **A document retried after the connector posted it.** The repeat has
  the same number and body, so the connector answers as it first did. A
  person cannot resend it under a new number.
- **A product suspended between checkout and packing.** The order stands,
  as a discontinued product's does today.
- **A document for a product whose binding was added later.** The
  external identifier is read when the document is written. A line with
  none refuses the document in Exchange, which is journalled and resent
  by a person after the product is bound.
- **The counter sells what an order reserved.** The packer finds the
  shelf short and amends; the amendment design owns that path. The next
  stock figure is below committed and is accepted (section 5.5).
- **A duplicate barcode or external identifier from the ERP.** The second
  record is refused and journalled; the first stands.
- **Clock.** `SellableUntil` is compared with the database's clock, one
  clock for the sweep and the reads.

## 10. Observability, security, testing

- **Metrics.** Per flow: records applied, unchanged and refused; cursor
  age; pull duration. Per location: age of `StockAsOf`, documents queued,
  age of the oldest unsent, open refused documents, the distance between
  the last number sent and `documentsThrough`.
- **Alerts**, each with a runbook under `docs/runbooks/`: stock at a
  location older than `Exchange:Stock:MaxAge` (default ten minutes); a
  document unsent for longer than `Exchange:Documents:MaxAge` (default
  fifteen minutes); any refused document open; import refusals rising
  across two full exchanges.
- **Security.** Exchange's client holds `catalog:import` and
  `inventory:import` and nothing else; both are in the realm export and
  §11's table, and neither is routed through the gateway. `exchange:admin`
  is routed. The connector is named in the chart as a party that receives
  order lines and no personal data (ADR-053), and both hops are registered
  (ADR-055) and budgeted under §9. An architecture or contract test holds the
  document and status bodies free of customer identity and address
  members.
- **The simulator** is `deploy/compose/erp-simulator`, on the pattern of
  the payment one, with scenarios for: a full catalogue; an incremental
  page; a product not for sale and one deleted; a price change; stock
  with batches, one inside the margin and one past expiry; a record
  Catalog refuses; a snapshot of two pages; a document accepted, one
  refused, one answered late; an outage. It must answer
  `documentsThrough` so that it advances with accepted documents; if
  static mappings cannot, the builder says in the PR what serves instead.
- **Tests** follow §12. Required beyond the obvious: a property test that
  available never counts a unit twice or drops one under any interleaving
  of reserve, amend, pack, document, stock figure, settle and release;
  every import twice with the same answer; a snapshot that zeroes an
  absent row and an unfinished one that does not; a bound product's price
  refused by hand; a draft invisible to every customer read; each flag of
  suspension lifted only by its side; the default allocation with one
  location matching today's journey unchanged; a reservation that names
  two locations; a batch crossing its `SellableUntil` between two reads;
  an outage, then the queue draining in order, then a full exchange; a
  refused document closed by a person settling its goods with the first
  figure read after the close and not with one read before it; a
  location made `External` a second time starting from a snapshot; a
  changes read of two pages settling only on
  the second; a cancellation delivered before `OrderPacked`; a price
  imported for a suspended product leaving it unorderable; a location
  disabled with a document unsettled; a stock source change refused
  while a line is committed; the recorded
  shapes of every changed contract; the journey with `Exchange:Mode` off
  passing unchanged.

## 11. What an adopter still brings

The connector for its ERP and its mapping of that ERP's units, price
types and warehouses to the protocol; the screens on which a person
completes and publishes a draft and reads the journal; a sourcing step
that names locations, if the default allocation is not enough; and a
location's address, zone and hours.

## 12. Sequence

- Locations, stock per location and batches (#2497) depend on the
  amendment design's decimal quantities (#2485) and on nothing in
  Exchange. They can be built first and are useful alone.
- The product's external identifier, barcodes, draft and suspension
  depend on the amendment design's unit and on nothing else here. They
  are not in any open issue; section 14 names the one to file.
- The order line's location and batch need the amendment design's
  amendment and packed step.
- Exchange (#2499) needs all three for its whole scope. Its import half
  needs only the first two, so it can land before the export half.
- Design #2498 extends the product record afterwards and is not waited
  for.

## 13. Chapters and decisions that move

New ADRs:

- The quantity on hand at a location has one owner, the platform or an
  external system, chosen per location; an external figure is absolute
  and names the last document it includes.
- Stock is held per location and batch, a reservation commits a product
  at a location until its sale is settled or released, and a batch inside
  its product's margin is not available. Amends §3.2's row for the stock
  context and the amendment design's fulfilment rule for an external
  location.
- A location is data owned by the stock context; the default allocation
  never splits an order.
- A product may be a draft and may be suspended by either of two sides,
  and a bound product's source-owned members are closed to hand edits.
  Amends the rule that a product is born published.
- One service owns the exchange with an external system and calls its
  neighbours' batch imports; it publishes nothing.
- The neutral ERP exchange protocol, version 1.

Chapters amended with the code: §3.2 (a new context and the rows of
three), §4.1 (the solution shape), §5 and §7 (the aggregates and the
ledger statements), §9 (the contracts and what Exchange consumes), §10
and §11 (the endpoints and permissions), §13 and §14 (the alerts, the
simulator and Compose), Appendix E, and `docs/protocols/README.md`.

## 14. Issues this design moves

- #2496 is closed by the pull request that lands this document.
- #2497 keeps its scope and gains: `StockSource`, `Rank` and `StockAsOf`
  on a location; the stock import of section 5.5 with snapshots and
  settlement; committed in place of reserved; the expiry sweep. Its
  fourth item becomes section 5.3.
- #2499 becomes the Exchange service, the protocol document, the
  simulator, the alerts and runbooks, and Catalog's two imports. It
  depends on the new issue below rather than on #2498.
- New: a product is born published and cannot be taken off sale and put
  back — external identifier, barcodes, accounting name, draft, the two
  suspensions and the closed members of section 5.1.
- New: an order line does not say where it is filled from or which
  batches were packed — section 5.6's members in Ordering, its contracts
  and the packing workspace.

## 15. Left to the builder

- The PR sequence within each issue, and migration order.
- Names of types, options, metrics, reason codes and runbook files.
- Whether committed is stored or derived (section 8).
- How the simulator advances `documentsThrough`.
- The lease that keeps one worker on a flow, and the backoff schedule,
  within §9's budget for the hop.
- The reason-code lists of the two Catalog imports and the stock import,
  provided every refusal this document names has a code of its own.
- Page sizes other than the two stated maxima.
