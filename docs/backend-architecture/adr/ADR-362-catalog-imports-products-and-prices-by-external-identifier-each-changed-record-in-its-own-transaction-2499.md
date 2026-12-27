# ADR-362 — Catalog imports products and prices by external identifier, each changed record in a transaction of its own (#2499), amending ADR-058, ADR-074, ADR-283 and ADR-293

**Decision.** `POST /v1/catalog/imports/products` and
`POST /v1/catalog/imports/prices` set what an external system owns of a
seller's products
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
finding each by its external identifier. Both are behind a permission of their
own, `catalog:import`, and convergent
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)).
A repeat leaves each record the first call applied as that call left it,
answering unchanged where it answered created or updated, and may apply one it
refused for a barcode that a later record of the same page gave up. The
caller is a service with no products of its own, so the call names the seller,
the third exception to
[§11.4](../11-identity-authorization.md)'s subject rule, and no ownership is
checked. It holds up to `ImportBatch.MaxRecords` records, and answers each, in
order, as created, updated, unchanged or refused with a `ProductErrors` code;
an answer about a product the seller has carries its id and its shelf life
margin, and a refusal carries neither. `ImportProductsCommand` and
`ImportPricesCommand` are `ISpansUnitsOfWork`: each reads what the page's
products hold in one query, answers a record that would change nothing from it,
and dispatches a command of its own for every other, so one refused record
leaves the rest applied. A record whose identifier an earlier one of the same
call has is refused. A product record states its members whole. An unknown one
becomes a draft
([ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md))
under its accounting name, which the display name copies once. A published
product's unit and currency are fixed, and a draft's follow the source. A
withdrawn product is refused both imports, but its deletion is answered
unchanged. A product not for sale is suspended by
its source, and one for sale again resumes. A deleted one is suspended too,
its record's other members unread, and one deleted before it was known is
answered unchanged and not drafted. The source's flag may be set on a draft,
which raises nothing; its publication then raises `ProductPublished` and
`ProductSuspended`, in that order.
`GET /v1/catalog/imports/products` answers one identifier's product, a
withdrawn one included, on the same permission.
**Why.** Entering a catalogue twice is what the exchange with an external
system removes, and a page of it is hundreds of products, where
[§6.3](../06-cqrs.md) admits one modified aggregate a transaction. A page in
one transaction would also let one bad record refuse the rest, or hold every
product's lock until the last. The read first is what lets a page finish: a
nightly exchange presents every product and most have not moved, and a page
that outlasts the request's deadline has committed what it reached, so the
same page sent again passes over that and goes on. The caller's permission is
not the seller's, since a seller's token would otherwise set what
`product.owned_by_source` refuses them, and one service imports for a seller
whose subject it does not hold. The flag on a draft is there because its source
may say a product is not for sale before a person publishes it, and publishing
would otherwise put it on sale until the source next changed it.
**Consequences.** Nothing calls the routes until an exchange service exists,
and no login the realm ships holds the permission. A page costs a handful of
round trips for each record that changes, so a first import over a slow link
may meet the deadline and be sent more than once. A page is not atomic: a
fault part way leaves the records before it applied. A barcode that moves
between two products is refused on the one that gains it until the one that
loses it has been imported, so it settles at the next full exchange. A record
refused for one member sets none, so a product whose source changes its unit
and takes it off sale at once stays on sale until a person acts on the
refusal; only a deletion passes over the rest. An identifier repeated in a
later page is an update and not a refusal, since nothing tells the two apart.
Nothing checks the order pages arrive in: the one caller sends them in order
and never an older read after a newer one, as
[ADR-332](ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)
has it for stock, so the stale repeat ADR-058 keys a route against does not
arise. A replica of the release before this one publishes a
draft its source suspended and announces no suspension, so an importer starts
only once every replica runs this one. The gateway's `catalog-write` and
`catalog-public` routes match these paths
([§10.2](../10-api-gateway.md)), and the endpoints' own permission is what
refuses a person there. This amends ADR-058's rule that a repeat is answered as
the first call was, [ADR-074](ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)'s
that a product's seller is never a body field and its writes are its seller's,
ADR-283's consequence that nothing imports
a product, and ADR-293's rule that a draft carries no suspension, which stands
for both of its routes.

**Amended by
[ADR-368](ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)**:
Exchange calls both imports and the read, for the one seller its deployment
names, under the first client to hold `catalog:import`.

**Amended by
[ADR-405](ADR-405-a-seller-keeps-a-bounded-number-of-drafts-and-the-search-first-reads-only-what-it-finds-3098.md)**:
an import drafts nothing past its seller's bound of drafts: the record of a new
product is refused, and the records of known ones apply.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
