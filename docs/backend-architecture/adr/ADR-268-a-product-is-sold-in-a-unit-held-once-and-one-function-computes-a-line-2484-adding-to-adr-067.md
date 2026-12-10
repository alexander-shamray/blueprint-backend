# ADR-268 — A product is sold in a unit held once, and one function computes a line's amount (#2484), adding to ADR-067

**Decision.** A product carries a unit, a quantity step and a quantity
tolerance, each fixed at publication as its currency is, and its price is the
price of one unit. `UnitsOfMeasure` in `Common.Domain` holds the units, by
their UN/CEFACT Recommendation 20 codes, and the decimal places a quantity in
each may have; no other type holds either, and a code it does not list is
refused. The step is positive and within the unit's precision, and the
tolerance is a fraction from zero to one saying how far above the ordered
quantity the packed one may be. The defaults are a piece, one and zero.
`ProductPublished` and the pricing reply carry all three as optional members,
and absent means those defaults. `LineAmount` in `Common.Domain` computes what
a line costs, the unit price times the quantity rounded half to even at
[ADR-067](ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md)'s exponent,
and Ordering's `Money` and the BFF's quote and order view call it
([§5.3](../05-tactical-ddd.md)). Until the order contracts' version 2 is
published, `PublishProductValidator` refuses every value but the defaults.
**Why.** Goods sold by weight are priced per kilogram and ordered in fractions
of one, and a product could say neither. The table is held once for ADR-067's
reason: Catalog judges a step against it and Ordering will judge a quantity,
and two copies could disagree on what a gram is. It differs from the currency
table in having no default, because most currencies have two decimal places
and no such number is right for most units. The tolerance is the product's and
not a service's setting, so one value reaches every reader the way the price
does. Multiplying a price by a whole number never needed rounding; by a
fraction it does, and a quote that rounds differently from the order shows a
total the customer is not charged. The refusal is there because an order line's
quantity is an integer in every contract, so a measured product could be
published and never ordered correctly. It is in the validator and not the
aggregate, because it is a release's limit and not a rule of the domain.
**Consequences.** Nothing a seller could publish before behaves differently,
and nobody can sell by weight yet: the members travel and no consumer reads
them. Lifting the refusal means replacing it with the rules `Product.Publish`
guards, or a bad step becomes a server error. A product published with the
wrong unit is withdrawn and published again. A new unit is a change to the
table, and the hosts that judge a quantity are released with it before Catalog
is ([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md));
one finer than `UnitsOfMeasure.MaxDecimalPlaces` is a migration too. Nothing
fails a build that multiplies a price by a quantity without `LineAmount`; a
reviewer does. The sum [§6.5](../06-cqrs.md) specifies in SQL agrees with it
while a quantity is whole, and has to change when one is not. Catalog's `Money`
keeps its own multiplication, which is not for a line.

**Note, 2026-12-10.** [§6.5](../06-cqrs.md)'s query totals each line with
`LineAmount` in its handler rather than in SQL, so it agrees with this record
whatever the quantity.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
