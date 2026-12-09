# ADR-286 — An order's address carries the delivery details and coordinates, and an erasure clears them with it (#2504), amending ADR-272

**Decision.** The order request's address takes
[ADR-272](ADR-272-a-customer-keeps-several-saved-addresses-each-with-its-delivery-details-2504-amending-adr-107.md)'s
delivery details under the names, widths and rules a saved address has: an
apartment, an entrance, a floor, an entry code, a comment for the courier,
whether to leave the parcel at the door, and a latitude and longitude, sent
together or not at all. Each is optional. `Address` holds them as
`DeliveryDetails`, a value object whose `None` is an address without them, and
`ordering.Orders` holds them as `ShipTo` columns beside the five parts, each
nullable but `ShipToLeaveAtDoor`, which is false by default, under a check that
refuses half a pair of coordinates. **An erasure clears them with the rest of
the address**, to none. Staff who may see a buyer read them in the order list's
`buyer`
([ADR-274](ADR-274-staff-list-orders-behind-a-permission-of-their-own-and-a-buyer-shows-only-under-a-second-2507.md)).
**Shipping's read of the address does not carry them yet**: the reply
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
gives Shipping keeps its five parts, and handing the details to a carrier is a
change to Shipping's own table.
**Why.** ADR-272 gave a saved address its details and left the order without
them, so a client that prefilled the checkout from the book sent them and
Ordering dropped them, and the coordinates the order-amounts design's pricing
step reads had nowhere to be stored. The saved address's names and rules are
kept, so a client copies an address across and an address that saves is one an
order accepts. The details are columns of the address and not a table, for
ADR-272's reason: they are read, stored and erased with it and never alone.
Shipping waits for a pull request of its own because the change contract keeps
two services' migrations in two.
**Consequences.** Ordering holds a door's entry code in the order's row, which
is the financial record, until an erasure clears it, and in
`OrderConfirmedDomainEvent`'s outbox payload for as long as
[`docs/personal-data.md`](../../personal-data.md)'s `ordering.OutboxMessages`
row keeps one, which no erasure shortens, as for the rest of the address. It is
personal data there, never logged and never repeated in a refusal, and nothing
encrypts it beyond what encrypts the database. **The version before this one
does not know the columns.** An order it places has no details, which is true of
it, but an erasure it runs clears the five parts and leaves the details. A
client therefore sends a detail to `POST /v1/orders` only once every Ordering
replica runs this version, and a rollback past this record after that leaves the
details on each order an erasure then anonymises. Until Shipping's change lands,
the details reach a person who reads the order and no courier.

**Amended by [ADR-290](ADR-290-shipping-reads-an-orders-delivery-details-keeps-them-with-its-address-and-hands-them-to-the-carrier-2580.md).**
Shipping's read carries the details, Shipping keeps them with its copy of the
address, and the carrier's booking carries them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
