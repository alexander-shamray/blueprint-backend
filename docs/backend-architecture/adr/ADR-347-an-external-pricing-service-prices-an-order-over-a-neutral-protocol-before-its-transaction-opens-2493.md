# ADR-347 — An external pricing service prices an order over a neutral protocol, asked before the order's transaction opens (#2493), amending ADR-339 and ADR-345

**Decision.** `Ordering:Pricing:Mode` says who prices what stands beside an
order's goods. `BuiltIn`, the default, is
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)'s
rule. `External` puts a pricing service in its place, behind the same port,
`IPricingStep`, and over a neutral protocol, version 1, whose document is
[`docs/protocols/pricing-v1.yaml`](../../protocols/pricing-v1.yaml). The service
is told the customer's id, each line's product, quantity, unit and amount, the
goods' total, the destination's postal code, city, country and coordinates, and
the codes the customer typed. It answers with charges and with discounts off a
line, off a charge or off the goods, or refuses one code with a reason. The
customer sees the refusal as `order.code_refused` with that reason, or as
`order.code_unknown` where the reason is `unknown`. Ordering taxes and adds up
as before.

An answer the document does not give is a fault: a charge or a discount of
nothing, a tip, a kind charged twice, or a discount above what it is off. So is
no answer inside `ExternalPricingHop`. A fault fails the quote and the order
alike as `order.pricing_unavailable`, a 503 the client may retry. The host
refuses to start in `External` without an address and a key, on an address that
is not `https` outside Development, or with any of the built-in rule's
`Delivery` keys stated beside it.

`PlaceOrder` is priced by a behaviour of its own, `PlaceOrderPricing`, between
the idempotency claim and the transaction ([§6.3](../06-cqrs.md)), and its
handler reads the figures from `PricedOrderContext`. The behaviour reads
[§8.5](../08-caching-redis.md)'s marker before it prices, and refuses a command
that has committed as `TransactionBehavior` would.

**Why.** [The order-amounts
design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md)
asks for it (its section 5.5): promotions and loyalty are an adopter's own
system, and no table of options stands in for one. A handler that asked the
service itself would hold its transaction, and a pooled connection, for as long
as a third party takes. `ISpansUnitsOfWork` is §6.3's way to make a slow call,
and it refuses a command that carries an idempotency key, as this one does.
Asked outside the claim instead, a replayed command would ask again for an order
that exists. The marker is read first for the retry that finds its claim gone:
without that read an order already placed could be answered as one that cannot
be priced. The hop stays inside [§9.7](../09-messaging.md)'s band though a
third party's may leave it, because this is the one a customer waits on. A
retry is safe because a quote has no effect.

The answer is judged where it arrives because `Order` throws on a discount above
its line, and that would reach the customer as a 500. Guessing is worse than
refusing: an order placed without the discount a customer was shown costs more
than they agreed to, and one placed without its delivery charge is a loss nobody
is told of. The street and the name are left out because no price turns on them.

**Consequences.** A pricing service that is down stops every quote and every
order in that deployment, which the built-in rule never could. Its outcomes and
its latency are `ordering.pricing.duration`, by outcome, with no alert of its
own: the 503s spend the availability budget, whose alert pages. Prices are now
read before the order's transaction and not inside it. A price that moves
between the two is placed at the one read, as one that moved between the quote
and the order is.

The protocol has no call that says an order was placed. So a service must refuse
a code that may be used only once, and the document says so: the reservation the
design gives such a code, and the reference it puts beside a discount's, are
[#2494](https://github.com/alexander-shamray/blueprint-backend/issues/2494)'s.
There is no conformance suite, so an adopter's connector is held to the document
by nobody here.

No chart renders the three keys. The mode has a default in code, which
[ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)
excepts. The address and the key are a deployment's alone to answer, so that
record leaves their exception to this one: they are read only once the mode is
moved, and no deployment moves it yet. A deployed release therefore cannot
turn the mode on, and that is wanted: a discount may be granted only once every
replica knows one
([ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)),
and the chart that states the mode needs the service named as a processor, its
key's Secret, an egress rule and a rollout hold. Compose takes the mode from an
override, so the stack's totals do not move.

**Amended by
[ADR-348](ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)**:
Ordering's chart renders the three keys, from an address the rollout holds
empty.

**Amended by [ADR-349](ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)**:
the step prices a cart as well, which may have no destination yet. The service
is not asked then, and the answer is `order.destination_needed`. A cart is
still shown, at what its goods cost, where the service refuses or is down.

**Amended by [ADR-352](ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)**:
the protocol has a call that says an order is being placed, and one that ends
it. The service reserves what the order consumes, and a code that may be used
once is no longer refused.

**Amended by [ADR-429](ADR-429-what-nobodys-customer-asks-of-the-pricing-service-is-bounded-apart-3014.md)**:
a quote for nobody the platform knows as a customer goes through a client of its
own, with its own circuit and a bound on how many are open at once.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
