# ADR-290 — Shipping reads an order's delivery details, keeps them with its address and hands them to the carrier (#2580), amending ADR-275 and ADR-286

**Decision.** Ordering's `DeliveryAddresses.Get` answers
[ADR-286](ADR-286-an-orders-address-carries-the-delivery-details-and-an-erasure-clears-them-2504-amending-adr-272.md)'s
details beside the address's five parts: the apartment, the entrance, the
floor, the entry code and the comment for the courier, each empty where the
order has none, as the second line is; whether to leave the parcel at the door;
and the latitude and longitude as invariant decimal text, `pricing.proto`'s
form, both or neither. Shipping keeps them as columns of its
`shipping.DeliveryAddresses` row, under Ordering's widths and scale and a check
that refuses half a pair, and its address adapter refuses a reply wider than a
column, half a pair, or a coordinate out of range or finer than a millionth of
a degree, naming the field and never the value. **An erasure deletes them with
the row**, as retention does, so neither statement changes. **The carrier's
booking carries them** flat beside the address's parts, the entry code
included, as optional members of the carrier protocol's version 1. Where
ADR-286 says Shipping's read keeps its five parts, and where
[ADR-275](ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)
says a booking holds no coordinates, read this record.
**Why.** The courier is who stands at the door, and an apartment, an entry code
and "leave it at the door" are what get a parcel through it; ADR-286 stored
them on the order and left them there, because the change contract keeps two
services' migrations in two pull requests. This change has one: Ordering's read
selects columns its table already has. The details travel flat, as the order
request and a saved address carry them, so one name means one thing on every
wire. The coordinates are text and not a `double` for `pricing.proto`'s reason:
the order holds a decimal, and the copy stores what the order holds. An added
optional member is not a new protocol version
([`docs/protocols/README.md`](../../protocols/README.md), *Changing a version*),
and a carrier ignores a member it does not know (ADR-275).
**Consequences.** The carrier now holds a door's entry code and a comment that
may say anything, under its agreement with the adopter and outside any
erasure's reach, as it already held the street;
[`docs/personal-data.md`](../../personal-data.md) names them on its row. A row
Shipping stored before this version has no details and is not read again, so a
shipment booked from it carries none. The release order is free: a Shipping
before this version ignores the reply's new fields, and one after it, reading an
Ordering before it, stores none. A booking first sent before this version and
repeated after it goes under its first key with the added members, null where
the row has none, and the reverse on a rollback: one key with two bodies, which
a carrier answering a repeat as it answered the first reads the same, and the
key itself does not change
([`docs/protocols/README.md`](../../protocols/README.md), *Changing a key*).
The entry code is personal data in Shipping's row as in Ordering's: never
logged, and never repeated in a refusal.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
