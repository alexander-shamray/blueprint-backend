# ADR-340 — A product names its tax category once, and each line taxed at the default is counted and alerted on (#2492), amending ADR-126 and ADR-337

**Decision.** A product has an optional `TaxCategory`, an open code its seller
names when publishing it, or later through
`PUT /v1/catalog/products/{id}/tax-category`. A draft's may be changed as often
as its seller likes; a published product's is named once; and neither goes back
to none. Naming a published product's raises `ProductPublishedDomainEvent`
again, with the product as it stands and stamped as its next event
([ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)),
so a subscriber takes the category and orders the rest as it orders any event.
Ordering counts each placed line taxed at the table's default when its product
did not ask for it, in `orders.lines.taxed_by_default`, tagged with one of two
reasons: `uncategorised`, the product names no category, or `unrated`, it names
one the table has no rate for. A product that names the default itself is not
counted, and neither is any line where the deployment has no table. The count is
made by `OrderSummaryProjection` on the placement's own claim
([§13.3](../13-observability.md)), from `ordering.ProductUnits`. Any count
raises a ticket, `LinesTaxedByDefault` ([§13.6](../13-observability.md)).
Ordering's chart states the table as `jurisdiction.tax`, empty as shipped, which
renders no key. The render refuses a table the host would refuse at start, and
the `ordering-api` descriptor holds `jurisdiction.tax.rates` empty under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
until `7b0d19954b854535e013fe026169d3ee1ac4bbe9`, the last commit of the pull
request that added the table.
**Why.**
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)
taxes a product with no category, or an unknown one, at the default, because a
published product must not make an order unplaceable. The price of that is an
order at the wrong rate which succeeds, so it has to be counted to be seen, and
a person has to be told, since no later event corrects a line. The two reasons
are apart because two different people answer them: the seller names a category,
and the operator adds a rate. A category fixed at publication alone, as a unit
is
([ADR-268](ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)),
would have left every product published before this one on the default for good,
and the alert with no answer but a second product. One that could change freely
would need every subscriber to order two of them, and Ordering fills an empty
category and overwrites none. `ProductPublished` is raised again rather than a
new event added because its subscribers already take a later copy. It does not
keep the publication's stamp, as a republish does
([ADR-090](ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
because the outbox ages a row by its event: one as old as its product would
raise the alert on a stalled lane ([§13.6](../13-observability.md)). The count
compares the line with the product's own row rather than storing a flag on the
line, which would be a column written for a metric alone. It is made after the
commit because a handler's count includes orders that roll back.
**Consequences.** A category named wrongly on a published product cannot be
corrected: the product is withdrawn and published again. A bound product cannot
be, since its external identifier is never taken again
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
so its misspelt category is answered by a rate in the table under that name, and
one that is known and wrong stays. A category is checked for its spelling and
not against any table, since Catalog serves deployments whose tables differ, so
a misspelt one shows only as `unrated`. A deployment with one rate for
everything, which gives its products no category, is told so for every order
until it names the default on them or silences the alert. The reason is read
when the placement is projected and not when the line was priced, so a category
other than the default that arrives between the two is counted under `unrated`.
A line an amendment adds is not counted: it has no claim of its own, and the
next order for the same product is. The table is stated in a second rollout,
once a release that reads it is the stable track, and
[ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)
then refuses a rollback across it; a category in the table is at most fifty
characters and a rate has at most six decimal places, at the render as at start.
Compose gives Ordering no table, so nothing is counted there and the alert has
no game-day script.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
