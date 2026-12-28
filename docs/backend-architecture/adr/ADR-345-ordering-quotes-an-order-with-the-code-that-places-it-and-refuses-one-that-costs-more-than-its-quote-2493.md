# ADR-345 — Ordering quotes an order with the code that places it, the charges beside its goods come from one pricing step, and an order that costs more than its quote is refused (#2493), amending ADR-104, ADR-316, ADR-337 and ADR-339

**Decision.** `POST /v1/orders/quote` takes an order's content as `PlaceOrder`
takes it, with no command id and no substitution policy, and answers with the
whole breakdown: each line and each charge with its discount and its tax, the
totals, and the upper bound, which is the order's authorisation amount
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)).
It is behind `orders:write`. `OrderPricer` is the one computation behind both:
the quote builds the order `PlaceOrder` would add, reads its figures and drops
it. What an order costs beside its goods, but for the customer's tip, comes from
a port in Ordering's application layer, `IPricingStep`. It answers with charges,
each naming its tax category and not a rate, or refuses a code. The one
implementation is built in: a flat delivery charge for each currency, waived
where the goods come to more than a threshold, from `Ordering:Pricing:Delivery`.
It knows no code and refuses every one as `order.code_unknown`. Empty, which is
the default, delivery costs nothing. Once one currency's charge is stated, an
order in a currency with none is refused as `order.delivery_unpriced`, and a
currency delivered to for nothing is stated as zero. A request may carry a tip,
in whole minor units of its currency, which is the charge of kind `tip`
([ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)),
taxed in the category `Ordering:Pricing:TipTaxCategory` names, or at the table's
default. The host refuses to start on a charge that is not an amount of its
currency, or on either category where the tax table gives it no rate.
`PlaceOrder` may carry `QuotedTotal` and `QuotedUpperBound`, what the customer
was shown. Where either is below Ordering's own figure the order is refused as
`order.total_changed`, a 422 whose detail states both of Ordering's; where
neither is, it is placed at Ordering's.
**Why.** [The order-amounts
design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md)
asks for it (its sections 4.2, 5.5 and 5.6). The BFF's quote prices from Catalog
live and knows no tax table and no charge, so it would have to repeat Ordering's
rules to agree with the order, and every rule added to one would be owed to the
other. A quote that is the order, up to the point of saving, cannot disagree
with it. A price can still move between the two, and the refusal is what keeps a
customer from paying more than they agreed to; one that fell needs no question.
The step names a category and not a rate because the rates are the
jurisdiction's, and a rule that stated its own would tax delivery by a second
table. A currency nobody priced is refused because the other answer, delivery
for nothing, is a loss nobody is told of. The figures travel in the refusal's
detail, which a client shows, and not as members of their own: what it does next
is quote again, and that answers with every figure.
**Consequences.** This is the first part of
[#2493](https://github.com/alexander-shamray/blueprint-backend/issues/2493).
The neutral protocol for an external pricing step, with its simulator, is not
built, and neither are discounts, which only it would grant, nor the reservation
that holds a single-use code, so a code has no use yet. No chart renders
`Ordering:Pricing`: an exception to [§15.3](../15-cicd-deployment.md)'s rule
that a key joins a chart when a host reads it, named here as
[ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)
asks, since only the deployment can say what delivery costs. A charge may be
granted only once every replica runs the release that carries ADR-339, and the
chart that states it needs the rollout to hold it empty until then, as it holds
the tax table. A tip needs no configuration, so a client offers one only once
that release is everywhere; a replica older than this one ignores the member,
and places the order without it and without judging the quoted figures. The
BFF's quote stays for one release of overlap and lacks every charge, so a
deployment that charges for delivery moves its clients to this one first. This
quote needs the whole address, though nothing built in reads it, and a screen
with none yet cannot ask it. It refuses a basket with a product it cannot price,
where the BFF's names the product and prices the rest. It calls no peer, so it
still answers while Catalog is down, on prices that go stale.

**Amended by
[ADR-346](ADR-346-what-an-order-is-charged-beside-its-goods-is-a-chart-value-the-rollout-holds-empty-2493.md)**:
Ordering's chart renders `Ordering:Pricing`, so the exception to §15.3's rule is
over.

**Amended by
[ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)**:
a pricing service behind a neutral protocol may take the built-in step's place,
and `PlaceOrder` is priced before its transaction opens rather than by its
handler.

**Amended by
[ADR-420](ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)**:
an order held to a time and still unpaid when it ends takes the current unit prices, a higher one only once its
customer accepts it. Its charges stay the ones it was placed with.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
