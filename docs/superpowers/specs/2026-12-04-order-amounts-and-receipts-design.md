# What an order costs, and the receipt for it — design

Date: 2026-12-04. Status: draft for the owner's approval. Frozen at write
time; where this document and the blueprint disagree, the blueprint wins,
and the PRs that follow amend the chapters and record the ADRs named in
section 13. It builds on
[`2026-12-04-payments-acquiring-design.md`](2026-12-04-payments-acquiring-design.md)
and
[`2026-12-04-measured-goods-and-order-amendment-design.md`](2026-12-04-measured-goods-and-order-amendment-design.md),
called the payments design and the amendment design below.

## 1. Intent

An order here costs the sum of its lines and nothing else. A real one
also carries tax, usually a delivery charge, often a discount, and in
many countries is not legally sold until a fiscal receipt has been
issued for exactly those figures. ADR-053 and ADR-062 name the tax model
and the fiscal integration as things an adopter brings. This design
builds the neutral half of both, so that what an adopter brings is a
table of rates and a connector, not a change to every service that
carries an amount.

Nothing here names a country, a tax or a fiscal operator. The first
adopter is the same product repository as the two designs before it.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. Every order line records the tax it bears: a category, the rate that
   category had when the line was priced, and the amount.
2. An order carries charges beside its lines — delivery first — and
   discounts against lines and charges, and its total is all of them.
3. Charges and discounts come from one pricing step, in Ordering, that
   the checkout quote and the placed order both use. Built in, it is a
   flat delivery charge from configuration and no discounts. An adopter
   replaces it with a pricing service behind a neutral protocol.
4. The customer is never charged more than the total, and the upper
   bound, they were quoted.
5. A receipt is issued for a sale once the order's content is final and
   paid, and for a refund, through a neutral receipt protocol with a
   simulator; or not at all where a deployment needs none.
6. Receipts are records of their own, kept for as long as the
   jurisdiction's configuration says, and the customer can read theirs.

**Non-goals.**

- Any real tax table, pricing rule, promotion engine, loyalty scheme or
  fiscal connector.
- Tax that depends on the buyer: business customers, exemptions, cross-
  border supply. One deployment serves one jurisdiction (ADR-053).
- Tax that depends on the seller. Every seller's products are taxed by
  the deployment's table.
- A receipt at the moment of charge, before the order's content is
  final: an advance receipt, or a provider that fiscalises only inside
  its charge call and must be given the lines then. Section 4.4 says
  what that costs an adopter.
- Corrections of an issued receipt other than by a refund receipt.
- Sending a receipt to the customer through the fiscal operator.
  Operators that deliver by email or telephone need the customer's
  contact, which is a processor decision under ADR-053; here the
  customer reads the receipt in the client.
- Invoices.
- A basket held on the server.

**Anti-goals.**

- A tax rate, charge or discount rule is written in code.
- Two services compute a total for the same order.
- A receipt is issued twice for one sale or one refund, or shows figures
  that are not the order's.
- A fiscal operator being down stops orders being placed, paid or
  despatched.
- An amount on any contract is negative.

## 3. Constraints

- The operating contract, the style guide, exact pins, warnings as errors.
- ADR-053: no type, template or branch names a country; what varies by
  jurisdiction is configuration in one options class per service,
  validated at start, and a made-up jurisdiction must pass with no line
  of code changed. Its statement that no order, line or contract carries
  a rate is the one this design supersedes.
- ADR-062: the domain is a reference implementation. A tax model stays
  nobody's legal advice: the reference ships a model, never a table for a
  real country.
- ADR-067: rounding half to even at the currency's exponent; one holder
  of exponents; money columns are `decimal(19,4)`. Money is never
  negative, so a discount is a positive amount taken off.
- ADR-035: events carry identifiers, not personal data.
- §9's rule of one synchronous hop per inbound request (ADR-017). The
  BFF's quote already spends its hop on Catalog, which is why the quote
  moves (section 4.2).
- §4.3: `Common.Application` admits mechanism only. The pricing port is
  Ordering's.
- §3.3: a new service needs all four criteria. Section 4.3 argues them.
- The amendment design's line-amount function is the only place a price
  is multiplied by a quantity.

## 4. Approaches

### 4.1 Where tax rates live

1. **A table in Ordering's jurisdiction configuration, keyed by a
   category the product carries (chosen).** It holds whether prices
   include tax, the categories and each one's rate. A rate is copied
   onto the line when the line is priced, so a later change to the table
   does not move an order.
2. **The product carries its rate.** No table, but a rate changed by law
   means republishing every product, and the seller sets a number that
   is the deployment's to set.
3. **A tax service.** Rejected for the reference: a network call to
   multiply by a fraction.

### 4.2 Where the figures are computed

1. **In Ordering alone, which also serves the quote (chosen).** Ordering
   already prices lines from its own projection. It gains
   `POST /v1/orders/quote`, which runs the same code as `PlaceOrder` up
   to the point of saving. The BFF's checkout quote is retired after one
   release of overlap. One computation, and the quote's one hop is the
   pricing call.
2. **The BFF quotes and Ordering places, each calling a shared port.**
   Two computations that must agree, a second hop on the BFF's quote,
   and a model type in `Common.Application`.
3. **The quote is stored and the order placed from it.** It makes the
   quote a resource with a lifetime and storage.

A price can still change between the quote and the order. Goal 4 is kept
by `PlaceOrder` carrying what the customer was quoted (section 5.6).

### 4.3 Where receipts live

1. **A new service, Receipts (chosen).** It owns data no other service
   needs transactional access to; it has a different availability and
   compliance profile — a fiscal operator's outage must not hold up
   Payments, and its records are kept for years; one team can own it;
   and its interface is a handful of events and one read. All four of
   §3.3.
2. **A module in Payments.** The receipt is issued for a payment, but it
   is made of the order's lines, waits on a different third party, and
   would put a multi-year retention rule inside the service with the
   strictest change discipline.
3. **A module in Notifications.** Rejected: a receipt is a legal record,
   not a message.

### 4.4 Who issues the receipt

1. **Receipts calls a fiscal channel over one neutral receipt protocol,
   and the request names the payments it is for (chosen).** Where the
   payment provider is also the one that fiscalises, the adopter's
   connector for that provider implements the receipt protocol as well
   and uses the payment references it is handed. Receipts neither knows
   nor cares that both protocols end at one provider.
2. **The payment protocol's charge, capture and refund calls carry the
   receipt's content.** It fits a provider that fiscalises inside its
   charge call, but an order with a first payment and a supplement would
   get two fiscal documents, a one-step channel charges before the
   content is final, and the fiscal reference can arrive after the
   payment event is published. It would also reopen the payments
   design's protocol.

The cost of the choice is the fourth non-goal: a provider that can only
fiscalise inside its charge call is served only where the order's
content cannot change after checkout, and by a connector that carries
the content out of band. `Receipts:Mode` is `None` (the default, today's
behaviour) or `Channel`.

## 5. What an order costs

### 5.1 Tax

- `Product` gains `TaxCategory`, an open code fixed at publication;
  `ProductPublished` gains it as an optional member and Ordering's price
  projection keeps it.
- `Ordering:Jurisdiction:Tax` is configuration, validated at start:
  `PricesIncludeTax`, a default category, and for each category a rate
  from zero to one.
- A product with no category, or one the table lacks, is priced at the
  default category and counted in a metric with an alert: a published
  product must never make an order unplaceable.
- A line's tax is computed from its net amount (section 5.3) and its
  rate. With prices that include tax it is `net × rate / (1 + rate)`;
  with prices that exclude it, `net × rate`, added to the total. Each is
  rounded per line, half to even, at the currency's exponent, by one
  function in Ordering's domain beside the use of the line-amount
  function.
- The line stores category, rate and tax amount. An amendment recomputes
  the amount from the stored rate. A line an amendment adds or
  substitutes takes its rate from the table at that moment.
- With no table configured every rate is zero, tax amounts are zero and
  totals are what they are today.

### 5.2 Charges

An order has zero or more charges. A charge is a kind — an open code,
`delivery` being the one the reference ships — an amount, a tax category
and its own tax, computed as a line's is. Charges are fixed when the
order is placed; an amendment does not change them.

### 5.3 Discounts

- A discount is a positive amount taken off one line or one charge, with
  an open code saying what it was (`promotion`, `loyalty`) and an
  optional opaque reference from the pricing step.
- The pricing step may return a discount against a line, against a
  charge, or against the order. Ordering allocates an order-level
  discount across lines in proportion to their amounts, the remainder
  going to the largest line, so that every figure a receipt needs exists
  per line. A discount never exceeds what it is taken off.
- A line's net amount is its amount less its discounts.
- When an amendment changes a line's quantity, the line's discount is
  rescaled in proportion to its amount. A substituted or added line has
  none.

### 5.4 The totals

- `Subtotal`: the lines' amounts. `DiscountTotal`. `ChargesTotal`.
  `TaxTotal`. `Total`: net lines plus net charges, plus tax where prices
  exclude it.
- The amendment design's `AuthorisationAmount` is computed the same way
  with each line at its upper bound.
- Every one of these is stored on the order and carried on its
  contracts, and no consumer recomputes one.

### 5.5 The pricing step

A port in Ordering's application layer. It takes the customer's id, the
currency, the lines with their amounts, the destination, and any codes
the customer entered. It answers with charges and discounts, or refuses
a code with a reason the client can show. It has two operations: a
**quote**, with no effect anywhere, and a **reservation**, which also
holds whatever a discount consumes at its source.

- **Built in** (the default): one delivery charge from
  `Ordering:Pricing:Delivery` — an amount per currency, a tax category
  and an optional threshold above which it is waived — and no discounts.
  A code is refused as unknown. A reservation holds nothing.
- **External**: `Ordering:Pricing:Mode` = `External` and a base address.
  The adapter, in Ordering's infrastructure, speaks the neutral pricing
  protocol, version 1, written down as an OpenAPI document beside the
  payments one, with a simulator in Compose whose scenarios cover a
  charge by destination, a percentage code, a fixed code, a refused
  code, a single-use code reserved twice, and an outage.
- The destination is the postal code, the locality, and coordinates
  where the client supplied them; never the street line or a name. The
  address gains optional coordinates, stored and erased with it. The
  pricing service is a processor named in the chart (ADR-053), and the
  hop is registered and budgeted under ADR-055.
- If an external pricing step is unavailable, the quote and the order
  both fail with a retryable error. Nothing is guessed.
- **The life of a reservation.** `PlaceOrder` reserves, with the order's
  id as the idempotency key, before it saves. A reservation refused —
  a single-use code another order holds — refuses the order with that
  reason. Ordering records an obligation with the order, and a worker,
  on the pattern of Shipping's fulfilment worker, calls **commit** when
  the order is confirmed and **release** when it is cancelled, at any
  stage; what a release after commit gives back is the source's rule.
  Each call carries an idempotency key and is given up at an age with an
  alert. A reservation neither committed nor released, because the order
  was never saved, lapses at the source after the time its capabilities
  read states, which the deployment sets above its payment window.

### 5.6 Quoting and placing

- `POST /v1/orders/quote` takes what `PlaceOrder` takes and returns the
  whole breakdown: lines with amounts, discounts and tax, charges, the
  totals, and the upper bound. It calls the pricing step's quote.
- `PlaceOrder` gains the codes, and `QuotedTotal` and
  `QuotedUpperBound`, all optional. Ordering computes its own figures
  and refuses with `order.total_changed`, carrying them, if either
  quoted figure is present and lower than its own. The reservation is
  released in that case.

## 6. Receipts

### 6.1 The service

Receipts is a worker with a small API, rendered by the scaffold. It
keeps, as a projection of events:

- the order's content, from the order's version 2 events: lines with
  product name, unit, quantity, unit price, amount, discount, tax
  category, rate and tax; charges likewise; the totals; and whether the
  order is packed. The product's name is a snapshot the order line now
  stores (section 9);
- what has been captured and refunded, with each payment's channel and
  reference, from `PaymentCaptured` and `PaymentRefunded`.

It holds no customer contact and no address. It holds the customer's id
only to answer the customer's own read, and joins Privacy's erasure set:
on erasure the id is replaced and the financial record kept, as §11
already says of an order retained for tax law.

### 6.2 When a receipt is due

- **A sale receipt**, one per order, when two things are both true: the
  order is packed, so its content is final; and the captured sum less
  refunds equals its total. On a channel that holds, that is the capture
  on despatch. On one that charges in one step it is `OrderPacked`, and
  a refund that settled before then — an amendment downwards — is
  netted into the sale and gets no receipt of its own. A first payment
  and a supplement make one receipt naming both.
- **A refund receipt** for each refund after the sale receipt is due,
  keyed on the refund's id (on the event's message id where a contract
  carries none). Its lines are, in order of preference: the lines the
  refund names — `RefundPayment` gains optional lines of line id,
  quantity and amount; every line and charge, where the refund returns
  all that was captured; otherwise none, and the receipt is by amount
  against the sale.
- A receipt is a row in `Pending` written in the same unit of work as the
  event that made it due.

### 6.3 Issuing

A worker claims pending rows and calls the fiscal channel with the
idempotency key `receipt:{ReceiptId}`, outside any unit of work, and
commits the answer under its lease:

- **Issued**: the operator's fiscal reference, the time, and what the
  customer needs to verify it — a URL, a code payload, or both. The row
  becomes `Issued` and `ReceiptIssued` is published.
- **Refused**: the content was rejected, or the channel cannot issue a
  receipt by amount. The row becomes `Refused` and `ReceiptFailed` is
  published. It is not retried: the same content would be refused again.
- **Unavailable**: retried on the dispatcher's ladder until
  `Receipts:GiveUpAge`, then `Abandoned` and `ReceiptFailed`. A
  jurisdiction that requires a receipt within a time sets the age to it.

Ordering consumes `ReceiptFailed` and flags the order for review with a
reason of its own; an alert fires.

Channels are named registrations, each with a capabilities read —
receipts by amount, refunds by line. `Receipts:Channels:ByPaymentChannel`
maps a payment channel's name to the fiscal channel that receipts its
payments, with a default; an order paid on two payment channels that map
to different fiscal channels is refused for review rather than split.

### 6.4 The receipt protocol

Version 1, an OpenAPI document under `docs/` beside the others.
`POST v1/receipts` carries the kind; for a refund, the sale's fiscal
reference; the seller's identity as the deployment configures it; lines,
charges and totals; the payments it is for, each with its channel name,
provider reference, amount and a means code; and the idempotency key.
`GET v1/receipts/{reference}`, and a capabilities read. The means is an
open code from `Receipts:PaymentMeans`, a map from payment channel name
with a default. The simulator covers issued, refused, unavailable, slow,
and a replay of the key.

### 6.5 Reading a receipt

- `GET /v1/receipts/{orderId}`, for the customer who owns the order, by
  a new authenticated gateway route: every receipt of the order with its
  kind, state, figures, fiscal reference and verification value. Also
  for `receipts:admin`.
- The BFF's order view shows whether a receipt exists and its state,
  from `ReceiptIssued`; the client reads the receipt itself from
  Receipts.
- Notifications gains one notice, on `ReceiptIssued`, saying the receipt
  for the order is ready. It carries no link and no verification value;
  neither is put on the broker.

### 6.6 Keeping them

`Receipts:Jurisdiction:ReceiptRetention` has no default and is required
at start: a deployment that runs Receipts must say how long it keeps
them. A retention service purges past it. In mode `None` the service is
not deployed and nothing is required.

## 7. Effect on Payments

Small, and nothing in the provider protocol:

- `PaymentCaptured` and `PaymentRefunded` carry the channel's name and
  the provider's reference, as optional members where they do not
  already.
- `PaymentRefunded` and `RefundPayment` carry the refund's id.
- `RefundPayment`, and the admin refund route, gain optional lines,
  which Payments passes through to `PaymentRefunded` without reading.

## 8. Contracts

The amendment design's version 2 order contracts gain, on every line: the
product's name, discount amount, tax category, rate and tax amount; and
on the order: charges, the five totals of section 5.4 and whether prices
include tax. If version 2 has shipped before this is built they are
added as optional members.

New:

| Contract | Kind | Carries |
|---|---|---|
| `Receipts.V1.ReceiptIssued` | Event | Order id, receipt id, kind |
| `Receipts.V1.ReceiptFailed` | Event | Order id, receipt id, kind, outcome (refused, abandoned) |

Additive: `ProductPublished` gains `TaxCategory`; section 7's members;
`PlaceOrder`'s request gains codes, the two quoted figures and the
address's coordinates.

## 9. Persistence

- Ordering: lines gain the product's name, discount, tax category, rate
  and tax amount; a charges table; the order gains its totals and the
  codes it was placed with; the address gains coordinates; a pricing-
  obligation table for commit and release; the price projection gains
  the tax category. Backfill: the name from the projection, no discount,
  the default category, rate and tax zero, no charges, totals from the
  lines.
- Catalog: `Products` gains `TaxCategory`, null meaning the default.
- Receipts: its order copy, its tally of captures and refunds, receipts
  with their state, attempts and answers.
- The BFF's projection: the breakdown and the receipt's state.

## 10. Races and failure

- **A capture before the order's final content has reached Receipts.**
  The sale receipt waits for both conditions of section 6.2, in either
  order of arrival.
- **A table of rates changed while orders are open.** Stored rates do not
  move.
- **A price changed between quote and order.** The quoted figures
  decide: Ordering's lower or equal, the order is placed at Ordering's
  figures; higher, it is refused and the client quotes again.
- **A reservation made and the order not saved.** It lapses at the
  source.
- **A commit or release that never succeeds.** The order stands; the
  obligation is abandoned at its age with an alert, and the adopter
  reconciles at the source.
- **A receipt refused after the money moved.** The payment is not
  reversed by the platform. The order is flagged, and the runbook says
  who decides.
- **A duplicate `PaymentCaptured` or `PaymentRefunded`.** One sale
  receipt per order and one refund receipt per refund id, by unique key.

## 11. Observability, security, testing

- Metrics: orders refused for a changed total, lines priced at the
  default category for want of one, pricing step outcomes and latency,
  commit and release outcomes, receipts by state, time from due to
  issued, receipts pending by age. Alerts for a refused receipt, an
  abandoned one, pending age, and an abandoned obligation, each with a
  runbook.
- `receipts:admin` is a new permission. The customer's read binds the
  subject from the principal against Receipts' own record. Both new
  outbound hops get their NetworkPolicy egress and chart values, and the
  pricing and fiscal services are named as processors in the chart.
- Tests follow §12. Required beyond the obvious: the tax function for
  inclusive and exclusive prices in a two- and a zero-exponent currency;
  a property test that per-line allocation of an order discount sums to
  the discount exactly; a property test that the totals are consistent
  under any amendment; the quote and `PlaceOrder` returning identical
  figures for identical input; a made-up jurisdiction with its own table
  passing the journey with no code changed, which is ADR-053's own test;
  the journey with receipts off and on; a first payment and a supplement
  producing one sale receipt; a one-step channel amended down producing
  one sale receipt at the final total and no refund receipt; every race
  of section 10; both simulators' scenarios; recorded shapes of every
  contract.

## 12. Sequence

Tax, charges, discounts, the quote and the pricing step depend on the
amendment design's version 2 contracts and on nothing in the payments
design. Receipts needs the payments design's capture and refund (its
sixth and seventh pull requests). The reservation worker and Receipts
can each be built last without holding up the rest. Nothing here changes
the payments series' second pull request.

## 13. Chapters and decisions that move

New ADRs:

- An order carries tax, charges and discounts, and a rate comes from the
  jurisdiction's configuration. Supersedes ADR-053's statement that no
  order, line or contract carries a rate, and narrows what ADR-062 says
  an adopter must bring to the table of rates itself.
- Ordering computes every figure and serves the quote; charges and
  discounts come from one pricing step with a built-in rule and a
  neutral protocol; the order refuses figures above those quoted.
- A discount's source is told when an order is placed, confirmed and
  cancelled.
- Receipts is a service; a receipt is due when the order is packed and
  paid, and is issued through one neutral protocol that names its
  payments.

Chapters amended with the code: §3.2 (a new row, and Ordering's,
Payments' and Catalog's), §4.1 (the new service), §5 (the aggregate and
its money), §6 (the quote's move), §9 (contracts and the two new hops),
§10 and §11 (routes and permissions), §13 and §15 (the new workload),
Appendix E.

## 14. Left to the builder

- The PR sequence within section 12's order.
- Names of types, options, metrics, review reasons and reason codes.
- The shape of the pricing protocol's requests, within section 5.5's
  limit on what is sent.
- Whether Receipts' API and worker are one host or two.
- Table shapes, indexes and migration order.
- Thresholds, ages and pacing.
