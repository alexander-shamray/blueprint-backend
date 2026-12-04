# Measured goods and order amendment after picking — design

Date: 2026-12-04. Status: draft for the owner's approval. Frozen at write
time; where this document and the blueprint disagree, the blueprint wins,
and the PRs that follow amend the chapters and record the ADRs named in
section 12. It builds on
[`2026-12-04-payments-acquiring-design.md`](2026-12-04-payments-acquiring-design.md)
and assumes its capture step exists.

## 1. Intent

A grocer sells two kinds of goods: those counted in pieces and those
measured — by weight, mostly — whose exact quantity is known only once
someone has put them on a scale. The reference domain can express neither
the second kind nor the moment at which an order stops being what the
customer asked for and becomes what was actually packed.

This design gives a product a unit and a quantity step, makes quantities
fractional from the catalogue to the stock ledger, and lets an order be
amended with actual quantities between confirmation and despatch. The
customer is charged once, for what was packed.

The first adopter is the same separate product repository as the payments
design's. It sells both piece-priced and weight-priced goods; that is the
owner's stated requirement. Nothing here names it.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. A product carries a unit of measure and a quantity step. A piece-priced
   product is the default and behaves exactly as today.
2. A quantity is a decimal everywhere it travels: basket, order line,
   reservation, stock level, contracts.
3. A confirmed order can be amended with actual quantities until it is
   marked packed: lower, a line removed, or higher within the product's
   tolerance.
4. The amount authorised at checkout covers the tolerance, the amount
   captured is the amended total, and the rest of the authorisation is
   released. One charge.
5. Stock follows the amendment: a reservation's lines become what was
   packed before the reservation is fulfilled.
6. The customer is told the final total.
7. An amendment can replace a product with another and add a product,
   under a substitution policy the customer chose at checkout.
8. An amendment the customer has to agree to — one their policy does not
   cover, or one that takes the total above the amount held — is put to
   them as a proposal they accept or decline within a time limit.
9. An accepted proposal above the amount held is paid for by a
   supplementary payment before it is applied.
10. Whoever packs has a workspace: a queue of orders to pack, an order to
    work through, and the calls to claim, amend, propose and mark packed.

**Non-goals.**

- Warehouse logistics behind the workspace: zones, pick paths, batching
  several orders into one walk, barcode scanning (the ERP exchange spec
  brings barcodes), scales integration.
- Suggesting a substitute: the packer chooses one.
- The packer's client itself is built in `blueprint-frontend` from
  section 5.10's screens and calls; this spec fixes what it shows and
  calls, not its components.
- Stock per warehouse or location, batches and expiry: the ERP exchange
  spec.
- Tax, delivery fee, discount and the fiscal receipt: the next spec.
- Returns after delivery.
- Changing a published product's unit or step.

**Anti-goals.**

- A piece-priced order behaves differently from today in any observable
  way other than the type of its quantity on the wire.
- The customer is charged more than the amount they were shown as the
  upper bound at checkout without having accepted a proposal that says
  so.
- A packer sees a customer's name, address or contact.
- Two services compute a line's amount by different rounding.
- The order total and the captured amount disagree with no record saying
  why.
- A unit or its precision is written as a literal in more than one place.

## 3. Constraints

- The operating contract, the style guide, exact pins, warnings as errors.
- ADR-067: money is rounded at its currency's exponent, half to even, and
  one type holds the exponents. Every money column is `decimal(19,4)`.
- ADR-012 and §9's contract rules: changing a member's type is breaking
  and fails the recorded-shape tests, so a fractional quantity is a new
  contract version. ADR-026: what a consumer must recognise is deployed
  before the release that emits it.
- ADR-028: `AuthorisePayment` carries no subject. Payments refuses an
  amount that disagrees with its own record of the order; that check stays
  exact and is given the right number to compare against.
- ADR-045: the quantity bound is on a product's merged quantity, and the
  BFF and Ordering are the two holders of the rule.
- §3.2 leaves Inventory's knowledge of confirmation "against a real
  picking process". This design does not close that absence; it adds one
  name, the amendment, and says so.
- No type, option or document names a country.

## 4. Approaches

### 4.1 How the difference after picking is settled

1. **The order is amended (chosen by the owner).** Authorise the ordered
   total plus a tolerance; after picking the order takes actual
   quantities; capture the actual total. One charge and, later, one
   receipt. Costs a new operation on the order, a second amount on the
   order's contracts, and a tolerance to configure.
2. **The order is fixed and the difference refunded.** Ordering barely
   changes; the customer sees a charge and a refund, gets two receipts,
   and an overweight line can never be charged.
3. **Actual quantities live in a picking service the order does not
   know.** Rejected: the order's total and the captured amount diverge and
   every reader has to reconcile them.

### 4.2 How a fractional quantity is represented

1. **A decimal with three places (chosen).** `decimal(19,3)` in SQL and
   `decimal` on the wire, exact in both. Costs a second version of four
   contracts and about sixty typed sites.
2. **An integer count of a product's smallest increment** (grams, say).
   Keeps `int` on the wire, but the member's meaning changes per product,
   which §9 also calls breaking, and the actual weight needs a finer
   increment than the ordering step, so the increment ends up being a
   fixed thousandth — a decimal in disguise.
3. **A second, optional member beside the integer.** Rejected: the old
   member would carry a wrong value for a measured line.

### 4.3 Where a unit's precision is held

One holder in `Common.Domain`, beside `CurrencyMinorUnits` and for the
same reason: a table from unit code to the number of decimal places a
quantity in that unit may have. Codes are UN/CEFACT Recommendation 20
(`C62` one, `KGM` kilogram, `GRM` gram, `LTR` litre, `MTR` metre), which
are country-neutral and what receipt and ERP formats map from. The places
are: `C62` none, `KGM` three, `GRM` none, `LTR` three, `MTR` three. The
holder says how finely a quantity may be written and nothing else; whether
a quantity may come out higher than ordered is the product's tolerance
(section 5.1), so a product sold by the gram can have one.

### 4.4 What ends the time an order can be amended

1. **An explicit packed step (chosen).** The order gains a status between
   confirmed and shipped. Amendment is allowed until the order is marked
   packed, and Shipping books a carrier only for a packed order, so the
   final total exists before anything can be despatched or captured.
2. **Nothing: despatch closes it.** No new status, but Shipping books on
   confirmation today and despatches when the carrier collects, so an
   amendment would race the capture as the normal case.
3. **A timer after confirmation.** Rejected: picking takes as long as it
   takes.

## 5. The model

### 5.1 Catalogue

`Product` gains `Unit` (a code the holder knows), `QuantityStep` (a
positive decimal within the unit's precision) and `QuantityTolerance` (a
fraction from zero to one: how far above the ordered quantity the packed
one may be). All three are fixed at publication, as the currency is. The
defaults are `C62`, `1` and `0`. `ProductPublished` gains them as optional
members, which is additive and stays in version 1; a consumer that does
not read them sees a piece-priced product. The price is per one unit.

The tolerance is the product's, not a service's configuration, so that
the one value reaches every reader the way the price does: Ordering
through its price projection, and the BFF through the live pricing call
its quote already makes. Catalog's pricing answer gains the three
members.

### 5.2 A line's amount

One function in `Common.Domain` computes a line amount from a unit price,
a quantity and a currency: the product, rounded half to even at the
currency's exponent. Every site that multiplies a price by a quantity
calls it: Ordering's `OrderLine`, `PlaceOrderHandler`'s ceiling check, the
BFF's quote and its order view. Catalog's `Money` multiplication, which
does not round today, is not used for line amounts.

### 5.3 Ordering a quantity

- A basket quantity is a positive multiple of the product's step. The BFF
  quote and `PlaceOrder` both refuse anything else; Ordering reads unit,
  step and tolerance from its price projection, which gains the columns.
- `OrderLimits.MaxQuantity` bounds the merged quantity of a product as a
  number, whatever the unit, and becomes a decimal. `MinQuantity` is
  removed: the minimum is the product's step.
- `OrderLine` keeps `OrderedQuantity` and gains `Quantity`, the current
  one; they are equal until an amendment.

### 5.4 The two amounts of an order

- `Total` is the sum of line amounts at current quantities.
- `AuthorisationAmount` is the upper bound shown to the customer and held
  at the provider: the sum of line amounts with each line's quantity
  raised by its product's tolerance and cut to the unit's precision,
  fixed when the order is placed. Where every tolerance is zero the two
  are equal.
- Each line stores its upper bound, so a later change to a product cannot
  move it.
- `HeldAmount` is what Payments has actually authorised for the order:
  the first authorisation's amount, which reaches Ordering on
  `ConfirmOrder`, plus every authorised supplement (section 5.7a). It
  equals `AuthorisationAmount` on a channel that holds and the ordered
  total on one that charges in one step. It is the number an amendment is
  checked against.
- The checkout ceiling is checked against `AuthorisationAmount`.

### 5.5 Amendment

`AmendOrder(OrderId, AmendmentId, Lines)` where each line names a line of
the order by its id and gives its actual quantity. Order lines gain an
id of their own: after a replacement a product can sit on two lines, the
zeroed original and a new one, so a product no longer identifies a line.
The rule that a product appears once holds at placement and among lines
with a quantity above zero.

- Allowed only while the order is `Confirmed`. A packed, shipped,
  delivered or cancelled order refuses it.
- An actual quantity is within the unit's precision, is zero or more, and
  is at most the line's stored upper bound to be applied at once; above
  the bound it is put to the customer (section 5.6b). Zero removes the
  line from the total; the line stays on the order with quantity zero.
- A line the command does not name keeps its quantity.
- An amendment is applied only if the new `Total` is at most
  `HeldAmount`; the aggregate asserts it. One that would exceed it is put
  to the customer (section 5.6b).
- An amendment that leaves every line at zero is refused: that is a
  cancellation.
- The command is keyed by `AmendmentId` (ADR-058). An order may be amended
  more than once while `Confirmed`; each amendment that changes a quantity
  has a revision number one above the last, and a consumer ignores a
  revision it has passed. An amendment that changes nothing succeeds and
  raises nothing.
- The order raises `OrderAmended` with the revision, every line's ordered
  and current quantity, and the new total.

### 5.6 Packed

`MarkOrderPacked(OrderId)` moves a `Confirmed` order to a new status,
`Packed`, and raises `OrderPacked` with the final lines, the final total
and the last revision. It is convergent: repeating it changes nothing.
`MarkShipped` now expects `Packed`.

Whether an order waits to be packed is Ordering's configuration,
`Ordering:Fulfilment:PackingStep`, off by default. Off, the order is
marked packed in the same unit of work that confirms it, both events are
raised, and no amendment is ever possible: the reference behaves as
today. On, the order waits in `Confirmed` for the command.

Shipping creates its shipment on `OrderPacked` instead of
`OrderConfirmed`. That is the gate: no carrier is booked, nothing is
despatched and nothing is captured for an order still being packed.

Callers of both commands: the packing workspace's routes (section 5.10),
behind a new permission `orders:fulfil` for whoever packs orders; and the
same commands on Ordering's queue for an adopter's picking service.

The saga takes no part in amendment or packing: the aggregate guards the
status. It follows the contracts it already uses to their second version
(section 6), keeps the authorisation amount beside the total in its
state, sends `AuthorisePayment` with the authorisation amount, and passes
the amount `PaymentAuthorised` reports on `ConfirmOrder`, as an optional
member. Its despatch timeout still runs from confirmation; with the packing step on,
an adopter sizes it to cover packing.

### 5.6a Substitution and addition

An amendment line is one of three kinds: a quantity for a line the order
has (section 5.5); a **replacement**, naming a line of the order, the
product that replaces it and its quantity; or an **addition**, naming a
product and its quantity. A replacement or addition may not name a
product that is on a line with a quantity above zero: that is a quantity
change. It may name one whose line was zeroed, and gets a new line.

- The new product is priced from Ordering's price projection at the
  moment of the amendment, in the order's currency, and must be available
  there. Its quantity obeys its own step and precision; its upper bound
  is the quantity given, since it has already been weighed.
- A replacement sets the replaced line to zero and adds a line that
  records which line it replaces. An addition adds a line that replaces
  nothing. The order still shows what was ordered.
- `OrderLimits.MaxLines` and the quantity bound hold over the amended
  order.

The customer chooses a **substitution policy** at checkout, one value for
the order, carried by `PlaceOrder`:

| Policy | A replacement or addition |
|---|---|
| `Allow` | Applied at once if the new total is at most `HeldAmount` |
| `Ask` | Always a proposal |
| `Refuse` | Refused; the packer can only lower a quantity or remove a line |

`Ask` is the default when the client sends none. A deployment can narrow
the set it offers; that is the client's configuration.

### 5.6b Proposals and consent

An amendment is applied at once when its new total is at most
`HeldAmount` and it only lowers quantities, removes lines, raises a
quantity within a line's bound, or replaces or adds under `Allow`.
Otherwise it becomes a **proposal**: the same lines, not yet applied. The
policy governs replacements and additions only: under `Refuse` an
amendment containing either is refused outright, while a quantity above
its bound can be proposed under any policy.

- An order has at most one open proposal. A new one while one is open is
  refused; the packer withdraws the open one first.
- The order raises `OrderAmendmentProposed` with the proposal's id, its
  lines, the total it would give and its expiry. Notifications sends the
  customer one new notice by its existing rule — mail always, push where
  an app is named — as a notice about the order that preferences cannot
  switch off. Nothing promises its delivery inside the timeout: the
  buyer's client shows the open proposal on the order view it already
  polls, and that is the channel the timeout is sized for.
- The customer accepts or declines on Ordering's own routes, through the
  gateway, as they place and cancel today. A proposal expires
  after `Ordering:Amendment:ConsentTimeout` (default five minutes),
  scheduled on the broker (ADR-021). Declined, expired and withdrawn all
  close the proposal, raise `OrderAmendmentClosed` with the outcome, and
  leave the order as it was; the packer sees the outcome and packs within
  the bounds. Cancelling the order closes an open proposal with the
  outcome cancelled.
- Acceptance raises `OrderAmendmentAccepted` with the proposal's id, the
  total it gives and the supplement it needs, which is that total less
  `HeldAmount`, or nothing.
- Accepted with no supplement: the amendment is applied in the same unit
  of work and `OrderAmended` raised.
- Accepted with a supplement: the order waits for a supplementary payment
  (section 5.7a) and applies the amendment when it is authorised, raising
  `HeldAmount` by it. If it is declined or not paid before the same
  timeout, counted afresh from acceptance, the proposal closes as unpaid.
- An order with an open or accepted-and-unpaid proposal cannot be marked
  packed.
- Acceptance is the customer's own act: the subject is bound from the
  principal, and the order records who accepted and when, beside the
  proposal, as the record of consent.

### 5.7 Payments

- Its order record gains the authorisation amount beside the total, both
  from `OrderPlaced`. `AuthorisePayment`'s amount is compared, exactly as
  today, against the authorisation amount.
- On a channel that can hold, Start asks for the authorisation amount. On
  a channel that charges in one step, Start asks for the total: charging
  a margin and refunding it is the outcome this design exists to avoid.
- It consumes `OrderAmended` and replaces the total in its record.
- Capture on despatch takes the record's current total, as the payments
  design already says.
- The packed step makes an amendment after capture exceptional: it needs
  `OrderAmended` to be delayed past booking and collection. It is still
  handled. A lower total becomes a partial refund of the difference. A
  higher one cannot be collected: Payments flags the order for review
  with a reason of its own and publishes nothing, since no capture
  failed.
- On a one-step channel `HeldAmount` is the ordered total, so an
  overweight line within its tolerance is still above what is held: it
  becomes a proposal with a supplement like any other excess. Nothing
  special is configured for such a channel.

### 5.7a Supplementary payment

Payments keeps one intent per order today. A supplementary payment is a
second intent for the same order, numbered: the first is sequence zero,
each supplement the next number.

- Ordering sends a command of its own, `AuthoriseSupplementaryPayment`,
  with the order id, the sequence and the amount. Payments checks the
  amount against a pending-supplement record it builds from
  `OrderAmendmentAccepted`, as ADR-028 requires of the first.
- A supplement runs the payments design's whole lifecycle: it may need a
  customer action, read from the same action endpoint with its sequence;
  it is confirmed by notification or reconciliation.
- Its verdict is published as `SupplementaryPaymentAuthorised` or
  `SupplementaryPaymentDeclined`, never as the first payment's events.
  The saga is live in `Confirmed` through packing and has no transition
  for a payment verdict there, and Notifications and the BFF act on the
  first payment's events as facts about the order; separate contracts
  leave all three untouched. Ordering alone consumes the two, and applies
  or closes the proposal.
- The payments design's other contracts and its admin refund route carry
  an optional sequence: `PaymentActionRequired`, `PaymentCaptured`,
  `PaymentCaptureFailed`, `PaymentRefunded`, `PaymentRefundFailed`,
  `RefundPayment`. Absent means the first intent.
- On despatch every authorised intent of the order is captured so that
  the captured sum is the order's total: supplements in full, the first
  for the rest. A later lowering refunds from the newest intent back.
- Cancellation voids or refunds every intent.
- A supplement is an ordinary payment, so it also works on a channel that
  charges in one step, and is the only way to collect above the ordered
  total there.

### 5.8 Inventory

- `StockItem`'s available and reserved counts, reservation lines and the
  set-on-hand request become decimals of at most three places. Inventory
  does not learn units: it subscribes to nothing of Catalog's today and
  gains no subscription. A unit's precision is enforced where the unit is
  known, in Ordering. The atomic check-and-decrement statements keep
  their shape.
- Inventory consumes `OrderAmended`. For a `Reserved` reservation it moves
  each line to the actual quantity: a decrease returns the difference to
  available; an increase takes it from available. Physical reality has
  already happened, so an increase the ledger cannot cover takes what
  there is, leaves available at zero, and is counted in a discrepancy
  metric with a log line naming the product; it does not fail the
  amendment. A reservation in any other status ignores it.
- A replacement or addition is a new reservation line, taken from
  available by the same rule as an increase.
- A proposal reserves nothing: the goods are in the packer's hands and
  the ledger moves when the amendment is applied.
- Fulfilment on despatch then removes the amended quantities.

### 5.9 BFF and notifications

- The quote takes decimal quantities and returns, beside each line, its
  unit and step, and beside the total the authorisation amount, computed
  from the tolerances the pricing call returned, so a client can say "up
  to" before the customer pays.
- The order view shows ordered and current quantity per line, the unit,
  the total, the authorisation amount and whether the order is packed.
  The projection writes each column once today, so that arrival order
  never matters. Total and line quantities now change: they are
  overwritten only by a higher revision, which keeps arrival order
  irrelevant and is an amendment to ADR-051's model (section 12).
- Notifications gains one template, sent once, on `OrderPacked`, and only
  when the last revision is above zero: it carries the final total. It is
  about the customer's order, which is ADR-053's test. The confirmation
  template's `Amount` stays the ordered total.

### 5.10 The packing workspace

The workspace is Ordering's own, served by its API through the gateway
behind `orders:fulfil`. Everything it shows — lines, bounds, the policy,
the claim, the proposal — is Ordering's data, and its commands need a
synchronous answer, so a copy in the BFF would need contracts for each
of them and a new hop for the writes. The BFF has no hop to Ordering and
gains none. Ordering's price projection gains the product's name, which
`ProductPublished` already carries, for the lines and the product
search. A packer never sees a customer's name, address or contact: the
workspace's reads select none of them.

Ordering gains a **claim**: `StartPacking(OrderId)` records the packer's
subject and the time on a `Confirmed` order, and is refused while another
subject holds it; `ReleasePacking` gives it up; a claim lapses after
`Ordering:Fulfilment:ClaimTimeout` without an amendment. Amending,
proposing and marking packed require the caller to hold the claim.

| Route | Does |
|---|---|
| `GET /v1/packing/orders` | The queue: confirmed, unpacked orders, oldest first, each with its line count, whether it is claimed and by the caller or another, and whether a proposal is open |
| `GET /v1/packing/orders/{id}` | Lines with product name, unit, step, ordered and current quantity and upper bound; the substitution policy; the amount held and the current total; the open proposal and the last closed one's outcome |
| `POST /v1/packing/orders/{id}/claim`, `DELETE` the same | Claim and release |
| `GET /v1/packing/products?query=` | Products by name, with unit, step and price, to choose a replacement or addition |
| `POST /v1/packing/orders/{id}/amendments` | Section 5.5 and 5.6a's command; answers applied, proposed, or refused with the reason |
| `DELETE /v1/packing/orders/{id}/proposal` | Withdraw the open proposal |
| `POST /v1/packing/orders/{id}/packed` | Mark packed |

These are the only routes for the two commands of sections 5.5 and 5.6.
The buyer's side gains, on Ordering,
`POST /v1/orders/{id}/proposals/{proposalId}/accept` and `/decline`, with
the subject bound from the principal. The BFF's order view shows the open
proposal and an accepted one awaiting payment, from the three proposal
events.

The screens the packer's client has, as the content each must show:

```text
QUEUE                          ORDER 7F3A  (claimed by you)
-----------------------------  -----------------------------------
7F3A   6 lines   12 min        Policy: ask before substituting
9C21   2 lines    9 min  *     Held 12 400    Current 11 950
B044  11 lines    4 min  !
                               [x] Milk 1 l            2 of 2
* claimed by someone else      [ ] Apples, kg       1.2 -> [1.26]
! proposal open                    up to 1.320
                               [ ] Rye bread           1 of 1
                                   (out)  [Remove] [Replace...]

                               [Add product...]
                               [Propose to customer]  [Packed]

PROPOSAL OPEN  (expires 04:12)
Replace: Rye bread 1  ->  Wheat bread 1     +120
New total 12 070  (within the amount held)
Waiting for the customer...                 [Withdraw]
```

The client lives in `blueprint-frontend` as a role-gated area and gets its
own spec there; it polls the queue and the open proposal, as the buyer's
client polls its order.

## 6. Contracts

Version 2, because a member's type changes:

| Contract | Change |
|---|---|
| `Ordering.V2.OrderPlaced` | Line quantity decimal; lines gain unit; gains `AuthorisationAmount` |
| `Ordering.V2.OrderConfirmed` | Line quantity decimal; lines gain unit |
| `Inventory.V2.ReserveStock` | Line quantity decimal |
| `Inventory.V2.StockLevelChanged` | `QuantityAvailable` decimal |

New, in the version their owner now publishes:

| Contract | Kind | Carries |
|---|---|---|
| `Ordering.V2.OrderAmended` | Event | Order id, revision, lines (product, unit, ordered, current, unit price), total, currency |
| `Ordering.V2.OrderPacked` | Event | Order id, last revision, lines as above, total, currency |
| `Ordering.V2.AmendOrder` | Command | Order id, amendment id, lines (kind, product, replaced product, quantity) |
| `Ordering.V2.MarkOrderPacked` | Command | Order id |
| `Ordering.V2.OrderAmendmentProposed` | Event | Order id, proposal id, lines, the total it would give, the amount held, expiry |
| `Ordering.V2.OrderAmendmentAccepted` | Event | Order id, proposal id, the total it gives, the supplement and its sequence, if any |
| `Ordering.V2.OrderAmendmentClosed` | Event | Order id, proposal id, outcome (declined, expired, withdrawn, unpaid, cancelled) |
| `Payments.V1.AuthoriseSupplementaryPayment` | Command | Order id, sequence, amount, currency |
| `Payments.V1.SupplementaryPaymentAuthorised` | Event | Order id, sequence, reference, amount, currency |
| `Payments.V1.SupplementaryPaymentDeclined` | Event | Order id, sequence, reason |

Every line in these contracts carries its line id; `OrderAmended`'s lines
also carry the line each replaces, if any. `ConfirmOrder` gains the
optional amount held. The payments design's contracts listed in section
5.7a gain the optional sequence.

Additive in version 1: `ProductPublished` gains optional `Unit`,
`QuantityStep` and `QuantityTolerance`.

No message is ever published in both versions: a consumer bound to both
would handle each order twice, and the saga faults on a second
`OrderPlaced`. The move is three releases, by ADR-026. First, every
consumer gains its version 2 handler beside its version 1 one, while
producers still publish version 1. Second, producers publish version 2
only. Third, the version 1 handlers and contracts are removed. A product
with a unit other than `C62`, a step other than one or a tolerance above
zero cannot be published before the second release.

`OrderLimits` keeps its place in `Common.Contracts`.

## 7. Persistence

- Quantity columns become `decimal(19,3)` in Ordering, Inventory, Catalog's
  stock-level copy and the BFF's projection, by one migration per service
  that widens in place; existing integers are valid decimals. Each is
  mapped explicitly: the contexts' convention gives a `decimal` property
  the money precision, which is wrong for a quantity.
- `Orders` gains `AuthorisationAmount` and `Revision`; `OrderLines` gains
  `OrderedQuantity`, `Unit` and the line's upper bound. Backfill:
  authorisation amount equals the total, revision zero, ordered and bound
  equal quantity, unit `C62`. An order `Confirmed` at the migration stays
  so and is marked packed by the step's own rule on its next transition;
  the builder states how in the PR.
- `Orders` gains the substitution policy (backfilled `Refuse`, which is
  today's behaviour), the packing claim (subject, time) and one proposal
  (id, lines, state, expiry, who accepted and when), and `HeldAmount`
  (backfilled from the total of an order already confirmed). `OrderLines`
  gains its own id as the key and the line it replaces. The price
  projection gains the product's name.
- Payments' intents are keyed by order and sequence; existing rows are
  sequence zero. Refunds name their intent.
- The saga's state gains the authorisation amount.
- `Products` gains `Unit`, `QuantityStep` and `QuantityTolerance` with the
  defaults; Ordering's price projection gains the same three.
- Payments' order record gains `AuthorisationAmount`, backfilled from the
  total.

## 8. Races and failure

- **Amendment against packing.** One aggregate serialises them: an
  amendment is before the packed mark or refused.
- **Amendment against despatch.** Despatch follows packing by a booking
  and a collection, so `OrderAmended` reaching a consumer after
  `ShipmentDispatched` takes a long broker delay. Payments handles it
  (section 5.7). Inventory ignores an amendment for a fulfilled
  reservation and counts it in the discrepancy metric.
- **Amendment against cancellation.** The aggregate serialises them; a
  cancelled order refuses amendment, and an amended order cancels as any
  confirmed order does.
- **Cancellation with a proposal open or awaiting payment.** The proposal
  closes as cancelled, and Payments voids or refunds every intent of the
  order, a supplement in flight included.
- **Acceptance against expiry or withdrawal.** One aggregate decides;
  whichever is second is told the proposal is closed.
- **A supplement paid after its proposal closed.** The payments design's
  late-payment rule applies to the supplementary intent: it is voided or
  refunded and the order flagged for review.
- **Two packers.** The claim decides; an amendment from a subject that
  does not hold it is refused.
- **A claim left behind.** It lapses; an open proposal survives the lapse
  and closes by its own timer.
- **A repeated or stale `OrderAmended`.** Revision numbers make it a
  no-op in every consumer.
- **The quote and the order disagree.** The quote prices from Catalog live
  and the order from Ordering's projection, as today; the authorisation
  amount the customer is held to is the order's, returned by
  `PlaceOrder`.

## 9. Observability, security, testing

- Metrics: amendments by outcome, amended total against ordered total,
  stock discrepancies, captures above and below the ordered total. One
  alert, on the discrepancy rate, with a runbook.
- `orders:fulfil` is a new permission in the realm export and §11's
  table; the gateway routes for packing require it. Nothing here is
  anonymous. An architecture or contract test holds the packing reads
  free of customer identity and address fields. The gateway gains the
  packing routes and the two proposal routes.
- Metrics also: proposals by outcome, time to consent, supplements by
  outcome, claim lapses.
- Tests follow §12. Required beyond the obvious: the line-amount function
  against half-to-even cases in a two- and a zero-exponent currency; a
  property test that `Total` never exceeds `HeldAmount` under any
  sequence of amendments, proposals and supplements; the piece-only journey passing unchanged
  but for the quantity's type; a journey with a measured line amended down
  and one amended up; a replacement under each of the three policies; a
  proposal accepted within the amount held, accepted above it and paid,
  accepted above it and unpaid, declined, expired and withdrawn; packing
  refused while a proposal is open; capture across a first intent and a
  supplement summing to the total; each race of section 8; the recorded
  shapes of every new and versioned contract.

## 10. What an adopter still brings

Scales and scanners, pick paths and batching, a rule for suggesting
substitutes, and the styling of the packer's client. The reference proves
the commands with the workspace's endpoints and the journey test, run
with the packing step on.

## 10a. Sequence against the payments design

Units, decimal quantities, version 2 of the contracts, the packed step
and amendment in Ordering and Inventory depend on nothing in the payments
design and can be built beside it. The authorisation amount in Payments
needs that design's channels (its second pull request); capturing the
amended total and the refund of a late amendment need its capture and
refund steps (its sixth and seventh). Until those land, an amended order
is authorised for its bound and never captured, exactly as every order
is today. Substitution, proposals and the workspace's reads depend on
nothing in the payments design. The supplementary payment needs its third
and fourth pull requests (pending intents and notifications) and is the
last part of this design to be built; before it, a proposal above the
amount held is refused with a reason that says so.

## 11. Effect on the payments design

`PaymentAuthorised.Amount` becomes the amount held, which may exceed the
order total. The payments design's capture step and its treatment of a
lower capture are used as written. `CapturePayment` stays available to an
adopter and is not used by this design: the amended total reaches Payments
through `OrderAmended`.

## 12. Chapters and decisions that move

New ADRs:

- A quantity is a decimal in a unit, and one type holds each unit's
  precision. Amends ADR-045's bound to a decimal.
- An order may be amended while confirmed, and carries the amount
  authorised beside its total. Amends the rule of §3.2 that Payments
  compares the authorisation against the order total.
- An order is packed before it is shipped, Shipping books on packing, and
  the step is configuration that is off by default.
- Version 2 of the four contracts, and how version 1 leaves.
- The buyer's order read overwrites total and quantities by revision.
  Amends ADR-051.
- An amendment the customer has not allowed is a proposal they accept or
  decline, and the acceptance is recorded.
- An order may have more than one payment intent. Amends the payments
  series' one-intent-per-order rule and the idempotency keys built on the
  order id alone, which gain the sequence. A supplement's verdict has
  contracts of its own.
- Ordering serves a second audience, the packer, with no customer
  identity in its reads.

Chapters amended with the code: §3.2 (Ordering's, Inventory's, Shipping's
and Payments' rows), §5 (the money example and the aggregate), §6 (the
quantity bound and the buyer's read), §7 (the ledger statements' types),
§9.6 (the amount the saga sends, and what Shipping consumes), §10 and §11
(the endpoints and permission), Appendix E.

## 13. Left to the builder

- The PR sequence. A workable order: the unit holder and line-amount
  function; Catalog's unit, step and tolerance; version 2 contracts with
  decimal quantities end to end and no behaviour change, in section 6's
  three releases; the packed step, off; the authorisation amount;
  amendment in Ordering; Inventory's consumer; Payments' consumer; the
  BFF and the notification; the claim and the workspace's reads;
  substitution and addition with the policy; proposals and consent; the
  supplementary payment.
- Names of types, options, metrics and the review-reason code.
- Whether the removed line is kept at zero or marked, so long as the
  order still shows what was ordered.
- Migration order and index changes.
- The list of unit codes the holder ships with, provided the five in
  section 4.3 are among them.
