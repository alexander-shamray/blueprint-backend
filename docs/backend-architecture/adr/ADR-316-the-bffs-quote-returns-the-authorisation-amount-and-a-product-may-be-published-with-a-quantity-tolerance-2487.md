# ADR-316 — The BFF's quote returns the authorisation amount, and a product may be published with a quantity tolerance (#2487), amending ADR-311 and ADR-315

**Decision.** `Web.Bff`'s checkout quote returns `AuthorisationAmount` beside
`Total`: each product's merged quantity raised by the tolerance Catalog's
pricing reply carries, by `UnitsOfMeasure.UpperBound`, priced by
`LineAmount.Of` and summed, which is the number `PlaceOrder` fixes from
Ordering's projection. An absent `quantity_tolerance` is zero, as
`pricing.proto` says, and one outside zero to one is a contract violation and
the host's 500, as a step that is not positive is. `PublishProductValidator`
admits the tolerance `Product.Publish` guards, a fraction from zero to one
within `Product.ToleranceDecimalPlaces`, which amends
[ADR-311](ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)'s
rule that it refuse every tolerance but zero and ends
[ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)'s
consequence that the lift waits.
**Why.** The order is authorised for each line at its upper bound, so the screen
before payment has to say "up to" and how much; a client computing it would need
each product's tolerance and its unit's places, and two clients computing an
amount is two places to get the cut wrong, which is why the quote computes its
total
([§10.1](../10-api-gateway.md#101-responsibilities),
[ADR-045](ADR-045-the-checkout-quote-takes-quantities.md)). The validator was
the one thing keeping every tolerance at zero: `Product.Publish`, Ordering's
projection, `PlaceOrder`, §9.6's saga and Payments already admit and carry a
margin. ADR-315 made the lift wait until its release ran in every deployment,
by [ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order; there is no deployment to wait for, as the owner recorded on #2485 on
2026-12-09, so the lift and the quote land together.
**Consequences.** The quote prices from Catalog live and the order from
Ordering's projection, so the two amounts can differ across a price or a
publication in flight, and the authorisation amount that binds is the order's. A
Catalog newer than this host that answers a unit `UnitsOfMeasure` does not list
now fails the quote as a 500 where it was quoted before, since the bound needs
the unit's places. Until amendment lets a line follow what was packed, capture
still takes the record's total, so on a channel that holds and captures part an
order with a tolerance is authorised for more than it is charged, and the margin
is released unspent. A deployment made later starts from this release whole,
with no older saga or Payments to compare the total with an authorisation
amount.

**Amended by
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)**:
where a deployment's prices exclude tax, the quote's two amounts lack the tax
the order adds, until
[#2493](https://github.com/alexander-shamray/blueprint-backend/issues/2493)
moves the quote into Ordering.

**Amended by
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)**:
Ordering answers a quote of its own, with the tax and the charges in it, and
this one stays for a release of overlap.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
