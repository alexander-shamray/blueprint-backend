# ADR-337 — An order line keeps the tax it bears, at a rate from the deployment's own table (#2492), amending ADR-053, ADR-062, ADR-311, ADR-315, ADR-316 and ADR-333

**Decision.** `Ordering:Jurisdiction:Tax` is a table the deployment is given:
a rate from zero to one for each tax category, whether prices include the tax,
and the category a product is taxed in when it names none, or one the table
lacks. The host refuses to start on a table with no such default, or with a
rate out of range. Empty, which is the default, every line bears no tax and an
order costs what it did: the one value of
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)'s rule 1
a deployment may leave out. `ProductPublished` may carry a `TaxCategory`, kept
in `ordering.ProductUnits`, where a later copy of the event fills an empty one
and changes nothing else. When an order is placed, and when an amendment adds a
product, each line copies its category, its rate and the product's name, and
keeps them whatever the table or Catalog says later. A line stores its tax
amount, computed by `TaxRate.On` from the line's amount, rounded by `Money`
for that line alone, and computed again at the kept rate when an amendment
moves the quantity. The order stores whether its prices include tax.
`OrderBreakdown` is the one place the parts are added: the subtotal is the
lines, the tax is the sum of the lines' tax, and the total is the subtotal,
plus the tax where the prices exclude it. `AuthorisationAmount`, the checkout
ceiling and an amendment's bound are judged on totals made the same way. The
totals are not columns. `OrderPlaced`, `OrderConfirmed`, `OrderPacked`,
`OrderAmended` and `OrderAmendmentProposed` carry `SubtotalAmount`,
`TaxAmount` and `PricesIncludeTax`, and each of their lines `ProductName`,
`TaxCategory`, `TaxRate` and `TaxAmount`, all optional
([§9.2](../09-messaging.md)). A consumer reads these and recomputes none.
**Why.** [ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
left the tax model to the adopter because nothing held a rate, and
[ADR-062](ADR-062-the-domain-is-a-reference-implementation.md) repeated it, so
bringing one meant changing every service that reads an order
([the order-amounts design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md),
sections 1, 4.1, 5.1 and 5.4). With the lines holding the tax, what an adopter
brings is the table. A rate belongs to the jurisdiction and not to the
product: kept in Catalog, a change of rate would republish every product, and
one Catalog could not serve two deployments. The rate is copied because a
rate changed by law does not change an order already placed. Tax is rounded
per line because a receipt and a partial refund each state one line's. A
category no table knows is taxed at the default and not refused, since a
product once published must not make an order unplaceable; a table without a
default is refused at start for the same reason. The design stored the totals
on the order, and this keeps them derived: during a rollout a replica of the
release before amends an order without writing any total, and a stored one
would then be wrong until somebody noticed, where a sum over the lines cannot
be. The amounts are optional members and not a new version because an older
consumer reads `TotalAmount`, which still says what the order costs.
**Consequences.** A table is configured only once every replica runs this
release. The one before places an untaxed order, and amends a taxed line
without moving its tax. No chart renders the table until a later part of #2492
does, so a deployment cannot set it through Helm: an exception to
[§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart when a host
reads it. Catalog does not publish a category yet, so until it does
every product is taxed at the default, and nothing counts how many are. With
`PricesIncludeTax` off, the checkout quote `Web.Bff` gives is short of the
order by the tax, and the order is right:
[#2493](https://github.com/alexander-shamray/blueprint-backend/issues/2493)
moves the quote into Ordering. The buyer's order read shows the total with the
tax in it and does not break it down. Charges and discounts are not part of
this record; they join `OrderBreakdown` when they come. An order keeps the
basis it was priced on, so once the deployment changes whether prices include
tax, an amendment that would add a taxed product to an older order is refused,
and the order is packed without it. An order placed before the columns was
placed with no tax. Its lines take today's product name where the order
is still to be packed, and have none otherwise. A rate has six decimal places
at most, and a table with a finer one is refused.

**Amended by
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)**:
charges and discounts have joined `OrderBreakdown`, a line's or a charge's tax
is on its amount less its discount, and the order's tax is the charges' too.

**Amended by
[ADR-340](ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)**:
Catalog publishes a product's category, Ordering counts the lines taxed at the
default, and Ordering's chart renders the table, so the exception to §15.3's
rule is over.


**Amended by
[ADR-341](ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md)**:
the buyer's order detail breaks the total down, and gives each line its tax and
its rate.

**Amended by
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)**:
Ordering's own quote has the tax in it, and the table rates the charges of the
pricing step and the customer's tip.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
