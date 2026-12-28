# A price held for a limited time before payment — design

Date: 2026-12-28. Status: approved by the owner on 2026-12-28, who chose approach A (section 4) the same day.
Where this document and the blueprint disagree, the blueprint wins; the pull requests that build this record it as
ADRs. A line marked *(call)* was the writer's decision, which the owner approved with the rest.

## 1. Intent

An order fixes its prices when it is placed. The payment may come many minutes later, and nothing checks whether a
price moved in between. The owner wants that window limited, by rules an operator can change while the platform runs,
because the difference on an expensive product costs more than on a cheap one. Where the price has changed, the
customer is told and may agree or refuse.

## 2. Goals and non-goals

**Goals.**

1. Every new order says until when its prices are held.
2. How long is decided by rules on the price, changed without a restart.
3. A payment authorised inside the window is taken at the held price, whatever Catalog says by then.
4. After the window, a customer never pays more than they agreed to, and an order is never paid at a price that has
   since risen without the shop having a chance to ask.
5. The stock an unpaid order holds is freed after a bounded time.

**Non-goals.**

- Closing the delay between Catalog and Ordering's own copy of the prices. Section 9 measures it instead.
- Re-pricing an order that is already paid, or at capture. The amount was agreed at authorisation.
- A screen for editing the rules. They are a file first.
- Announcing a price change ahead of time, and signed price offers.
- Asking again about discounts and charges (section 6).

**Must not happen.** Two authorisations held for one order; an order paid at an amount its customer did not see; an
order that waits for ever.

## 3. How it works today

- `PlaceOrder` prices the order from `ordering.ProductPrices` and refuses one above the `QuotedTotal` the client
  sends (ADR-345).
- `OrderFulfilmentSaga` waits up to `StockTimeoutDelay` for stock, then sends `AuthorisePayment` with the order's
  amount and waits up to `PaymentTimeoutDelay`. On expiry it releases the stock and cancels.
- Payments keeps one intent for each order and sequence, and faults on an amount that is not the one on its own
  record (ADR-315, ADR-372). The provider's idempotency key is made from the order's id.
- Ordering already puts an amendment to a customer and takes accept, decline or expiry (ADR-335), and Notifications
  already tells them.

## 4. Approaches

| | A. Hold for a time | B. Check once before payment | C. React to every change |
|---|---|---|---|
| What | The price is firm until a deadline; compared after it | Compared when the payment is about to be sent | `PriceChanged` stops every unpaid order with the product |
| For | The customer knows where they stand; the shop's risk has a limit | Smallest change | The shop's risk is smallest |
| Against | The shop bears a rise inside the window | Leaves the longest wait, the customer's step at the bank, unchecked | Interrupts people while they pay, and races with every payment |

**Chosen: A.**

## 5. The window

**Start and end.** It starts when the order is placed and ends at `PriceHeldUntil`, which the order stores. It ends
early when the payment is authorised. A payment on delivery is authorised at once, so its price is firm from then
*(call)*.

**The rules** *(call: their shape and values)*. Configuration section `Ordering:PriceHold`:

| Key | Meaning | Default |
|---|---|---|
| `Enabled` | Off, orders behave as they do today | `false` |
| `DefaultWindow` | Used where no rule matches | 15 minutes |
| `Rules` | A list, each with `Currency`, `Measure`, `From` and/or `Below`, `Window` | empty |
| `ConsentTimeout` | How long the customer has to answer | 10 minutes |
| `OverallLimit` | From placing to the end of the last wait | 60 minutes |

`Measure` is `UnitPrice`, judged on each line, or `OrderTotal`. Each line takes the shortest window among the
`UnitPrice` rules that match it, or the default. The order takes the shortest of its lines' windows and of the
`OrderTotal` rules that match. So one expensive item shortens the whole order, and a large order of cheap items can
be shortened too.

An example, not shipped as a default because the amounts depend on the shop's currency:

| Currency | Measure | Condition | Window |
|---|---|---|---|
| the shop's | `UnitPrice` | from 50 000 | 10 minutes |
| the shop's | `UnitPrice` | below 1 000 | 30 minutes |
| the shop's | `OrderTotal` | from 100 000 | 10 minutes |

**Bounds.** A window is at least 10 minutes, the *minimum window*, which must stay above `StockTimeoutDelay`, or a
hold could end before the payment was asked for. `OverallLimit` is at least the longest window, plus
`ConsentTimeout`, plus the minimum window, so a customer asked after the first window has time to answer and then to
pay. The host refuses to start on a value outside these.

**Changing the rules.** They are read from a mounted file that reloads, by the mechanism ADR-113 made for operator
switches, and a file that is broken keeps the rules last read, as ADR-402 has it. A reload with a value out of bounds
is treated the same way. The deadline is stored on the order, so a change affects only orders placed after it.
`Enabled` is stored in effect too: an order placed without a deadline follows today's path to its end.

## 6. When the window ends without a payment

The saga keeps the deadline and arms its payment timer for it, in place of `PaymentTimeoutDelay`. When it fires:

1. **Compare.** Ordering reads the current unit price of each line from its own copy, in the order's currency.
2. **No price changed.** The hold is extended by the order's own window, counted from now. The payment in progress is
   left alone, so a customer at their bank notices nothing. The saga sends `AuthorisePayment` for the same attempt
   again: a payment already open answers a repeat without a second charge, and one that was lost is started. Without
   it, a window longer than Payments' redelivery ladder could be extended with no payment in progress.
3. **Any price changed.** The saga asks Payments to end the attempt and waits for one of two answers:
   - *already authorised*: the customer paid first, the held price stands and the order goes on;
   - *ended*: nothing is held and nothing can be. Ordering now re-prices, reading the prices once more.
4. **Neither the total nor the authorisation amount rose.** The new prices are applied, the customer is told if they
   pay less, and a new attempt starts under a new window. No question is asked: the
   owner approved asking only about a rise.
5. **Either of them rose.** Ordering opens a price proposal: each changed line's old and new price, the old and
   new total, and when it expires.
   - *Accepted*: the new prices are applied, and a new attempt starts under a new window.
   - *Declined*: the stock is released and the order cancelled as `price_declined`.
   - *No answer*: the same, as `price_unanswered`.

**The limit** *(call)*. Nothing runs past `PlacedAt + OverallLimit`.

- An extension is cut to the limit.
- A proposal expires at least the minimum window before the limit, so whoever agrees in the last second still has
  that long to pay.
- Where a cut would leave less than one minute to extend or to answer, or less than the minimum window to pay a
  lowered price, the order is cancelled as `payment_timeout`.

**What is compared.** Both figures, because which one the card is asked for depends on the payment channel: one that
cannot hold and capture a part is asked for the total (ADR-315). With products sold by weight one may fall while the
other rises. The proposal shows both where they differ.

**What is re-priced.** Unit prices only. Quantities, tax rates, charges and discounts keep what the order was placed
with, and tax is computed again on the new amounts. A discount above a line's new amount is cut to it. Discounts held
at an external pricing service stay held under the order's id (ADR-352) *(call)*.

**A product no longer sold** has no current price. Its line keeps the held price and does not count as changed,
because its stock is already reserved *(call)*.

**A new total at the checkout ceiling or above** cannot be placed, so the order is cancelled as `price_declined`
and the customer told the price change was the reason *(call)*.

## 7. The parts that change

**Ordering, the aggregate.** `Order` gains `PriceHeldUntil` and a price proposal, kept beside its amendment proposals
as the record of what was agreed and when. It is a type of its own, since an amendment exists only on a confirmed
order and a price proposal only on an unpaid one. Only the order's own customer answers it, at
`POST /v1/orders/{id}/price-proposals/{proposalId}/accept` and `/decline`, behind `orders:write`. An answer after the
expiry, or a second one, is a 409. A repeat of the same answer succeeds.

**Ordering, the saga.** Two states join: one waits for Payments to end the attempt, the other for the customer. The
saga holds the deadline, the overall limit and the attempt's number. The customer may cancel in either state. A wait
for Payments has a timeout; on expiry the order is compensated and cancelled exactly as a payment timeout is today.

**Payments.** An order's first payment gains an attempt number, 1 where it is absent. The attempt is part of the
provider's idempotency key from the second on, so a new amount is a new payment there and the first keeps the key it
had. A command to end an attempt is answered by what the attempt is:

| The attempt is | Payments does |
|---|---|
| Pending, with a reference | Asks the provider first. Paid there: applies that verdict, answers *already authorised*. Not paid: voids it, marks it ended, answers *ended* |
| Pending, no reference | The provider is being asked at this moment. Marks it ended, and answers only once that call is settled and anything it opened is undone |
| Authorised, captured or on delivery | Changes nothing, answers *already authorised* |
| Declined | Nothing; the decline is already the verdict |
| Unknown | Records the attempt as ended, so an `AuthorisePayment` for it that arrives late is acknowledged and opens nothing; answers *ended* |

*Pending* means only that no news has come, so a customer may have paid already; that is why the provider is asked
before anything is voided. The question to the provider is asked with no transaction or lock held, as every provider
call that opens a payment is (ADR-235), and its result is applied under the order's lock. A payment that is taken
between the question and the void makes the void fail; the command then asks again. *Ended* is therefore a promise
that no money is held, and the next attempt starts only after it.

If Payments cannot answer in time, the saga's wait for it expires and the order is cancelled as in a payment timeout
today. Money found later goes back.

A provider that reports money for an ended attempt has it returned by the reconciliation loop (ADR-255). It never
confirms the order. Unlike late money for a cancelled order it raises no review *(call)*: the order is alive, so that
review's reason would be false, and it would absorb a true one later. It is counted, and a return that fails is
raised as an unreturned payment is today. There is one *live* attempt for each order.

`AuthorisePayment` for a new attempt may arrive before Payments has recorded the new amount. It waits and is
redelivered, as a payment for an unknown order does, and does not fault.

**Contracts.** New members are optional on messages that exist. New messages: a command to end an attempt, its
*ended* answer, and Ordering's events for a hold extended, a price proposal opened, one closed, and an order
re-priced. The re-priced event carries the new line prices, total, authorisation amount and `PriceHeldUntil`. Every
service that keeps an order's total from `OrderPlaced` consumes it; a search for the consumers of `OrderPlaced` is
the first step of the plan.

**`Web.Bff`.** The buyer's order detail and its event stream show `priceHeldUntil`, the open proposal, and the new
totals once applied. This is the first place a waiting customer sees the question.

**Notifications.** Two new notices in every language and channel the amendment notice has: the price rose and needs
an answer by a time, and the price fell and was applied. They follow the amendment notice's consent rules. The
cancellation notice gains the two new reasons.

What the customer reads:

```
The price in your order has changed
  Coffee machine      100 000 → 108 000
  Total               100 500 → 108 500
Answer by 14:25, or the order will be cancelled.
  [ Agree and pay ]   [ Cancel the order ]
```

## 8. Races that need a test

- The authorisation and the end of the attempt cross: exactly one wins, under Payments' lock.
- The customer paid at the provider and Payments has not heard: the end of the attempt finds the money and keeps it.
- The attempt is ended while the provider is still being asked to start it, and Payments dies in between: *ended* is
  not answered until the money is known to be free.
- The end of an attempt overtakes the command that opens it.
- The customer accepts as the proposal expires: one outcome, and the later answer is a 409.
- The customer cancels in each new state: stock is released and nothing stays held at the provider.
- Money arrives for an ended attempt while the next is pending or authorised: it goes back, and the order is neither
  confirmed by it nor paid twice.
- The price changes again between the comparison and the re-pricing, or while the customer is thinking. The proposal
  is fixed when it is made, so the customer gets what they were shown, held for one more window.
- Any message above is delivered twice, or the process dies between two units of work.

## 9. What is measured

- Holds ended, by outcome: paid, extended, lowered, accepted, declined, unanswered, limit reached.
- Time to answer a proposal.
- The delay from `PriceChanged` being raised in Catalog to its row in `ordering.ProductPrices`, recorded after the
  write commits, with an alert. Until now nothing measured it (§13.7). A comparison is only as fresh as this copy.

No metric carries an order, customer or product id.

## 10. Release order

Consumers ship before producers (ADR-026), each release working with the switch off:

1. Contracts and Payments: attempts, and the end of one.
2. Consumers of the re-priced and proposal events: Notifications, `Web.Bff` and whoever the search in section 7
   finds.
3. Ordering: the hold, the saga's states, the customer's routes, with `Enabled` off.
4. The freshness metric and its alert. It depends on nothing above and may go first.
5. The operator turns `Enabled` on once every replica runs step 3.

## 11. Left to the builder

Names of states, messages, columns and metrics; whether an attempt is a row or a column; how the pull requests are
cut within the order above; and the wording of the notices.
