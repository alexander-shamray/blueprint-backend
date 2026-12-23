# ADR-367 — An ERP's connector serves a neutral exchange protocol and the platform polls it (#2499)

**Decision.** The platform exchanges with a system that already knows its
products, prices and stock over one neutral protocol, version 1, whose document
is
[`docs/protocols/erp-exchange-v1.yaml`](../../protocols/erp-exchange-v1.yaml).
A **connector** serves it: an adopter's own in front of its ERP, or the
simulator in this repository, `tools/erp-simulator`. The platform always calls
and the connector never does. Three flows are read and one is sent:

| Flow | Route | Whose the record is |
|---|---|---|
| Products, prices | `GET /v1/products`, `GET /v1/prices` | the ERP's, and Catalog keeps a copy |
| Stock of one location | `GET /v1/locations/{code}/stock`, and `/snapshot` | the ERP's, and Inventory keeps a copy |
| A sale packed at a location, then its status | `PUT /v1/locations/{code}/documents/{number}`, and `/status` | the platform's |

A read is asked for page by page, and each page ends in a **cursor** only the
connector can read. A read without one is of everything. A cursor the connector
no longer holds is a `410`, and everything is read again. A record is absolute,
never a movement, so one read twice is harmless. A stock read is consistent: its
pages share a `readId`, an `asOf` and `documentsThrough`, the number of the last
sale the figures already count. A connector that cannot state that number offers
no stock flow, and `GET /v1/capabilities` says which flows it does offer.
Every request carries one configured key as a bearer credential.
**Why.** An ERP is behind a firewall, is patched on its owner's schedule and has
no webhook to trust, so a platform that waited to be called would have no way to
tell silence from no change. A poll that fails is seen by the side that needs
the answer. The connector is the longer half of the work and is the adopter's,
so the document came before anything that speaks it, as
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
published the payment protocol. A cursor of the connector's own lets an ERP with
a change number, a timestamp or nothing but a nightly file each keep what it
has. `documentsThrough` is there because the two systems count the same shelf: a
figure taken after a sale already lacks its goods, and only the ERP knows which
sales those are
([ADR-332](ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)).
**Consequences.** An adopter writes and runs a connector. No conformance suite
holds it to the document: `tests/ErpSimulator.Tests` holds the simulator, and
`ErpProtocolDocumentTests` the figures under `x-caller`, which are the ones
[ADR-368](ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)'s
service calls with. A connector that states a number too high in
`documentsThrough` has goods sold twice, and nothing here can tell. A change
reaches the platform no sooner than the next poll. The two document routes are
in version 1 and nothing sends one yet; they join `x-caller` with the service's
export, and a connector may leave the capability `false` until then.

**Amended by
[ADR-370](ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)**:
Exchange sends the documents and their statuses, at the figures `x-caller` now
holds.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
