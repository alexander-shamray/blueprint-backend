# ADR-420 — An unpaid order's held price is compared with the current one, and a higher one is its customer's to accept (#3193), amending ADR-335 and ADR-345

**Decision.** Once an unpaid order's price has been held for its time, Ordering compares it with the current one. It
holds an unchanged price for longer, takes a lower one, and puts a higher one to the order's customer. `Order` makes
each of these decisions and the fulfilment saga only asks for them.

1. **Three commands on `ordering-commands`.** `CheckHeldPrices` extends the hold where no price changed
   (`OrderPriceHoldExtended`) and otherwise says that one did (`OrderPricesMoved`). `RepriceOrder` applies the current
   prices where the order costs no more by them (`OrderRepriced`) and otherwise opens a proposal
   (`OrderPriceProposed`). `ExpirePriceWait` ends an order that waited too long. Each names a payment attempt and
   changes nothing on an order that is not `AwaitingPayment` or is held to no time: `CheckHeldPrices` and
   `ExpirePriceWait` the attempt the order is on, `RepriceOrder` the one to begin. A command for any other attempt
   changes nothing. The attempt is raised only where the order takes the current prices, changed or not, or its
   customer accepts a proposal. No payment is confirmed while a proposal is open.
2. **What is compared.** Only the unit prices, read as a new order's are, by `IProductPriceReader`. Quantities, tax
   rates, charges and discounts stay those the order was placed with, and the tax is computed again. A discount is cut
   to what its line now costs, and its grant is kept, so a price that rises again finds it whole. A product with no
   current price, one now sold by another unit, and a table whose prices no longer treat tax as the order's do each
   leave the line at its held price.
3. **Which way it moved.** The price rose if the total or the authorisation amount did. A product sold by weight can
   lower the first and raise the second.
4. **A proposal** is kept in `ordering.OrderPriceProposals` with the prices it would give each line, both amounts and
   the instant it expires, `ConsentTimeout` of
   [ADR-418](ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)'s rules after it opened or earlier, so that an answer still leaves time to pay. The order's own
   customer, and nobody on their behalf, answers at `POST /v1/orders/{id}/price-proposals/{proposalId}/accept` or
   `/decline`, behind `orders:write`. An acceptance applies the prices that were shown, whatever is current by then.
5. **How an answer is met.** The same answer again is a 204. One to a proposal that ended another way, or past its
   time, is a 422 `order.proposal_closed`. Two answers at once are settled by the proposal's state, a concurrency
   token, and the later is a 409. An order that is not the caller's is a 404, staff's included.
6. **How the order ends.** `price_declined` for a decline, and for a price no order may come to, which is not put to
   anyone. `price_unanswered` for a proposal nobody answered. `payment_timeout` where nobody was asked or too little
   time was left. Each has the origin `workflow`. Any other cancellation closes an open proposal as `cancelled`.
7. **The proposal has no timer of its own.** The saga's wait ends it, through `ExpirePriceWait`.
8. **A re-pricing is no amendment.** It does not move `Revision`. The staff order list ranks its total by the attempt,
   in `PricedAttempt`, over a placement's and never over an amendment's.

**Why.** [The price hold design](../../superpowers/specs/2026-12-28-price-hold-design.md) asks for it (its sections 6
and 7). A price that fell needs no question, since nobody objects to paying less. One that rose is a change to what the
customer agreed to, so only they can agree to it, as with an amendment.

The design has a closed proposal answered with a 409. The amendment's answer is a 422 for the same broken rule, and a
client that knows one would misread the other.

A timer of the proposal's own, as an amendment has, could disagree with the saga's about when the wait ended. An
amendment needs one because no saga waits for it.

An external pricing service is not asked. It prices charges and discounts
([ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)),
and those stay as they were placed.

Opening a proposal changes no column of `ordering.Orders`, so a cancellation in the same moment would have committed
beside it and left a question open on a cancelled order. `OrderingDbContext` therefore writes the order's row with each
new proposal, and the row version settles the race. A filtered unique index was rejected: it stops a second open
proposal and not the cancellation.

**Consequences.** Nothing sends the three commands yet, and nothing reads `OrderPricesMoved`: the saga does both from
[#3195](https://github.com/alexander-shamray/blueprint-backend/issues/3195) on. Until then no order is re-priced, and
the hold is off as shipped. Before it is switched on, every replica of Ordering and of each consumer of these events
has to run a release that knows them
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)).

`RepriceOrder` cannot tell whether the earlier attempt's payment has ended. Its sender must have heard so
([ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)), or a customer could pay the old amount of an order that has a new one.

The current price is the one Ordering has heard of. One that changed a moment ago in Catalog is compared as it was.

A delivery charge is not looked at again, even where the goods now come to more or less than what waives it. The
customer is charged for delivery what they were told at checkout.

Expiry is exact for an answer and not for the order: past `expiresAt` an answer is refused, and the order stands until
the saga's command arrives.

**Amends**
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md), under which an amendment was the only thing a customer was asked about and each question had a timer
of its own, and
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md), under which the price an order was placed at was the price it was paid at. Each is otherwise
unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
