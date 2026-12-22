# ADR-074 — A seller reads their own products and withdraws one, and a withdrawal is final

**Decision.** `Product` records its `Seller`, the subject of the request that
published it, and never a body field ([§11.4](../11-identity-authorization.md)).
A product's writes are its seller's: `ProductOwnership.IsCallers` gates
`ChangePriceHandler` and `WithdrawProductHandler`, and any other caller gets
`ProductErrors.NotFound`, as a caller cancelling another customer's order
does. `POST /v1/catalog/products/{id}/withdrawal` is keyed under
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)
and stamps `WithdrawnAt` through `Product.Withdraw`, whose
`ProductDiscontinuedDomainEvent` Catalog's mapper publishes as
`ProductDiscontinued` ([§9.3](../09-messaging.md)). A withdrawal is final:
nothing undoes one, and both a second withdrawal and a price change after
one are `ProductErrors.Withdrawn`, a rule failure
([§10.5](../10-api-gateway.md)). Both public reads hide a withdrawn product, so
the listing leaves it out and the one-product read answers it as an unknown
id ([§6.5](../06-cqrs.md)), and the pricing hop leaves it out of a quote as it
does an unknown id ([§9.7](../09-messaging.md)).
`GET /v1/catalog/products/mine` lists the caller's own products, withdrawn
ones included with their `WithdrawnAt`, newest first
over a `(SellerId, PublishedAt, Id)` seek, behind `catalog:write` and the
gateway's `catalog-own` route ([§10.2](../10-api-gateway.md)). No new
permission: whoever publishes holds `catalog:write` already.
**Why.** A seller could publish and could neither see what they had published
as a set nor take a product down, and the `ProductDiscontinued` that
Ordering's projection consumes had no publisher. Final rather than
reversible, because Ordering's projection re-lists a product on any price
newer than its withdrawal watermark ([§6.6](../06-cqrs.md)): a price change
after a withdrawal would put the product back on sale with no one having
decided to. Refusing it in Catalog keeps that one rule true at its source,
up to the publisher clock §6.6 already names: two replicas' skew can still
stamp a price committed just before a withdrawal later than the withdrawal.
Ownership arrives with withdrawal because a withdrawal anyone holding
`catalog:write` could make on anyone's product is a hole, and the price change
had the same one. A 404 rather than a 403, because a 403 confirms the
product exists. A literal gateway route rather than the catch-all, because
the own list names a caller and `catalog-public` is anonymous at the edge.
**Consequences.** Nothing records who published a product before this
column, and the seeder publishes as nobody, so those rows keep a null seller,
belong to no caller, and cannot be repriced or withdrawn through the API
until an operator sets their `SellerId` in SQL, after which that seller acts
through the API. A direct update of the price or of `WithdrawnAt` would
stage no event, and Ordering's projection would go on selling the product at
its old price. A seller who withdraws by mistake publishes again under a new
id, and orders already placed keep the old one, whose name the BFF's
projection still holds. The BFF consumes no
`ProductDiscontinued`: a withdrawn product's name stays readable on the
orders that bought it, which is the reason to keep it. A deep link to a
withdrawn product now answers 404 where it answered the product, including
for a buyer who ordered it.

**Amended by
[ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)**,
which stamps a product's events in the order its writes committed. The
*Why*'s residual, two replicas' skew stamping a price committed before a
withdrawal later than it, stands as written because it was true when it was
written, and the record that closed it is ADR-075.

**Amended by
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)**:
a bound product's price is its source's, so "a product's writes are
its seller's" no longer holds for it, and `ChangePriceHandler` refuses it as
`ProductErrors.OwnedBySource`. The own reads gain one product's,
`GET /v1/catalog/products/mine/{id}`, so `catalog-own` matches the `mine`
path with a catch-all of its own, and "a literal gateway route" above reads as
a route of its own that routing ranks above the public catch-all.

**Amended by
[ADR-301](ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)**:
a product's writes are its seller's but for the operator's suspension,
which a caller holding `catalog:admin` sets on any seller's product with no
ownership check.

**Amended by
[ADR-362](ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)**:
a product an import drafts has the seller the call names, and an import writes
a seller's bound products under `catalog:import` with no ownership check.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
