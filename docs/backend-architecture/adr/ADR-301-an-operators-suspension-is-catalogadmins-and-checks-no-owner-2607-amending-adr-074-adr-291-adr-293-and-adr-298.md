# ADR-301 — An operator's suspension is catalog:admin's and checks no owner (#2607), amending ADR-074, ADR-291, ADR-293 and ADR-298

**Decision.** `PUT /v1/catalog/products/{id}/suspensions/operator` requires
`catalog:admin`, the operator's permission
[ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)
made, and `SetSuspensionHandler` loads its product with no ownership check: an
operator sets or lifts `SuspendedByOperator` on any seller's published product
that is not withdrawn, bound or unbound, and one with no seller. The handler
asks the claim as well as the route's policy, as
[§11.4](../11-identity-authorization.md) asks of a permission that overrides
ownership: the route answers a caller without it 403, and the handler answers
`product.not_found`, as to a stranger, only one that reaches it without the
claim, past a route whose policy was dropped. The source's route is unchanged:
`catalog:write` and
[ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)'s
check. Both routes still refuse a draft as `product.draft`, and only the
source's refuses a bound product
([ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)).
**Why.** ADR-293 gave the operator's route to `catalog:write` only until a
platform operator had a permission of its own, and ADR-298 gave them one. While
the route was `catalog:write`'s, a seller could set and lift the flag that says
a person on the platform took their product off sale, so
[ADR-291](ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)'s
two sides were one. The ownership check goes because an operator sells nothing:
under it every product would be not found to them, so ADR-074's "a product's
writes are its seller's" holds for every write but this one.
**Consequences.** A seller can no longer lift an operator's suspension, nor set
one on their own product, and asks the operator; a deployment whose realm
grants `catalog:admin` to nobody has nobody who can set the flag. A client of
the previous release that calls the operator's route under `catalog:write` is
refused with a 403 once this release serves it. `catalog:admin` now covers the
category tree and the operator's suspension, so a grant made for the one gives
the other. `CatalogPermissions.Admin` keeps the string at the composition root,
and the handler spells it again as `SetSuspensionHandler.OperatorPermission`,
since Application cannot reference Api, so a test holds the two equal.

**Amended by
[ADR-392](ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)**:
an operator's suspension also takes the product out of the listing's search
until it is lifted.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
