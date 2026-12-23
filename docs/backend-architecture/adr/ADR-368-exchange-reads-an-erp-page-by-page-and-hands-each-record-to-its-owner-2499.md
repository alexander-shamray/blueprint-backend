# ADR-368 — Exchange reads an ERP page by page and hands each record to its owner (#2499), amending ADR-052, ADR-332 and ADR-362

**Decision.** `src/Services/Exchange/` is a service of its own, one API host
with a worker in it, that speaks
[ADR-367](ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md)'s
protocol. It owns no product, price or figure. It owns how far each **flow** has
been read, the open refusals, and which product each external identifier names.

`Exchange:Mode` is `Off` by default, and the host then registers no worker and
no client and needs no credential. `Http` names one connector, one seller and
the addresses of Catalog and Inventory, each required, and any other value stops
the host. A deployment has one connector and imports for one seller.

**A cycle** reads the products, then the prices, then the stock of each location
whose stock source Inventory says is `External`. For each page the worker:

1. asks the connector for it;
2. hands every record to its owner in one call, `catalog:import`'s routes
   ([ADR-362](ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md))
   or `inventory:import`'s
   ([ADR-332](ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)),
   under a client that holds those two permissions alone;
3. writes, in one transaction, the cursor, the refusals and the products named.

A page handed over whose third step failed is handed over again, which both
imports take as they took the first. Prices and stock wait until the products
have been read whole once, unless the connector offers no products. A flow is
read whole on its first read, once a day at `Exchange:Import:FullAt`, after an
outage of `FullAfterOutage`, when the connector no longer holds its cursor, when
Inventory holds no confirmed figure of the location, and when a person asks.
Where Inventory does not say which locations are `External`, each stock flow
already begun has failed.

**One lease** covers the whole cycle. It is renewed before each page, and the
page's transaction holds it, so a page that outlived it moves nothing.

**A refusal** is kept under the flow, the external identifier and, for stock,
the batch: the owner's code, or this service's own for a record the protocol
does not have and for a figure whose product the seller lacks. It is deleted
when the record is accepted, and when a read of everything does not repeat it. A
price is kept by its product and not by its currency too, so a corrected
currency ends the refusal it was refused for.

A person holding `exchange:admin` reads `GET /v1/exchange/status` and `GET
/v1/exchange/refusals`, and asks for everything again, or for one flow, by `POST
/v1/exchange/full`. No gateway route reaches them. **Why.** The two owners would
each have to know a cursor, a connector's key and an outage's rules, and Catalog
cannot say when Inventory may begin. One service that owns the conversation
leaves each of them an import any caller could use. It is one host because the
person's routes read the tables the worker writes, as Receipts' do.

The calls are HTTP and not the gRPC
[§9.7](../09-messaging.md) gives a synchronous hop, because the imports are HTTP
routes and one caller is no reason to serve them twice. They are a worker's, so
no customer waits, and each is outside any transaction ([§6.3](../06-cqrs.md)).
Exchange publishes and consumes no message: an owner's answer is what moves a
cursor, and an event would carry none.

One lease rather than one a flow, because the order of the flows is part of the
rule, and because both imports leave it to their one caller never to send an
older page after a newer one. The refusals and the map are tables and not
aggregates: a page writes hundreds of rows, and the unit of work admits one
aggregate, which is the flow whose cursor moves.

**Where this departs from
[the design](../../superpowers/specs/2026-12-08-erp-exchange-design.md).** Its
section 5.7 has an API and a worker as two hosts and keys a price's refusal by
currency as well, both answered above. It gives the full read a schedule, which
here is a time of day.
**Consequences.** The sales the platform packs are not sent yet, so this service
names no settled order to Inventory, and what an `External` location fulfilled
stays committed there. **`Http` is therefore not for production until the export
lands**; the documents, their statuses, a location's settlement and the person's
resend and close are that part.

It has no chart, no canary record and no alert, so its image is published and
nothing rolls it. The gateway's route to it comes with the chart, whose fence
has to admit the gateway. `exchange.import.records` and
`exchange.import.page.duration` are what an alert will read. Until then a flow
that fails is seen in its status and its log alone, and Inventory's own age of a
location's figures.

It is the third host to hold a grant, and the first whose grant writes: a stolen
secret can rewrite the catalogue's prices for any seller. It does not refuse a
token wider than its grant, as the two workers of
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
do; the client's scope is the cap
([ADR-077](ADR-077-a-workers-token-is-capped-by-its-clients-scope-and-the-realm-gate-reads-the-cap.md)).

A stock figure whose product Catalog does not hold is refused, and heals at the
next read of everything rather than as soon as the product arrives. The shelf
life margin a sellable-until instant is worked out from is the one Catalog last
answered with, so where the connector offers no products a changed margin is not
seen. Changing `Exchange:Seller` over a database that has imported leaves the
map naming the first seller's products, so it takes an empty database. A record
Catalog refuses for a barcode another product still holds is refused until the
next read that carries it. A cycle that finds Catalog slow delays every later
flow, stock among them, since all of them share the lease.

This amends ADR-052's count of the hosts that hold a grant, and the consequences
of ADR-332 and ADR-362 that nothing calls their routes.

**Amended by
[ADR-370](ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)**:
Exchange consumes three events, sends each packed sale and names the settled
orders, so `Http` is for production too. Its host has a second worker, and a
person has two more acts.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
