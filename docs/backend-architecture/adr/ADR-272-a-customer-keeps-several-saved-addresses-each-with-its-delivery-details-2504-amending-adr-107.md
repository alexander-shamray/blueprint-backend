# ADR-272 — A customer keeps several saved addresses, each with its delivery details (#2504), amending ADR-107

**Decision.** `bff.SavedAddresses` holds an address book: a row is keyed by
the customer's id and an address id, and a customer has up to
`AddressLimits.MaxPerCustomer` of them. Three routes under
`/v1/saved-addresses` read the whole book, save one address under its id and
delete one ([E.6.12](../appendix-e-reference-domain.md#e612-the-saved-delivery-address)).
**The client mints the address id**, so a save is a `PUT` that a repeat
leaves as it was, and the key begins with the customer, so an id names a row
in its own customer's book and nothing in another's. A save under a new id in
a full book is refused, and one under an id already there replaces it. The
read is not paged: [§6.5](../06-cqrs.md) excepts a collection its own write
bounds, because a cursor over fewer rows than a page has nothing to turn to.

**An address carries optional delivery details**: an apartment, an entrance,
a floor, an entry code, a comment for the courier, whether to leave the
parcel at the door, and a latitude and longitude, which are sent together or
not at all. The text is held to
[ADR-213](ADR-213-an-address-part-holds-no-control-format-or-separator-character-2166-amending-adr-107.md)'s
rule and to a width, the coordinates to their range and to
`AddressLimits.CoordinateScale`. An apartment, an entrance and a floor are
text, because a floor is "ground" as often as a number.

**`/v1/saved-address` stays**, as one fixed entry of the same book: the one
whose id is the empty GUID. A row saved before the book existed is that
entry, and the list shows it among the others.

**An erasure deletes the book.** The handler's delete and the save's lock
were by customer already, and now cover a range rather than a key; each
address keeps its own `ErasedUnder`, so
[ADR-135](ADR-135-a-saved-address-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-saved-1172-amending-adr-107.md)
decides each on its own, and each is counted.
**Why.** [ADR-107](ADR-107-the-bff-keeps-a-customers-saved-delivery-address-and-an-erasure-deletes-it-473.md)
kept one address of five fields, so a customer who orders to a home and an
office typed one of them every time, and a courier at a block of flats was
given a street and nothing to open the door with. A server-minted id would
have made the first save a `POST`, which needs an idempotency key to survive
a lost reply ([§8.5](../08-caching-redis.md)), and this host keeps none. The
details are columns of the address and not a second table, because they are
read, replaced and erased with it and never alone. A table of its own for the
book, with the single row left where it was, was rejected: the version before
this one erases `bff.SavedAddresses` alone, so a request it handled during a
rollout, or after a rollback, would have left the book behind and reported
the erasure done. Dropping the single route was rejected because a client is
built against it.
**Consequences.** The BFF holds more about a customer's home than it did, and
an entry code opens a door: it is personal data in
[`docs/personal-data.md`](../../personal-data.md), never a log attribute and
never in a refusal's text, as ADR-107 has every part, and nothing encrypts it
beyond what encrypts the database. **The version before this one matches a
customer's rows by customer alone**, so against a book of several its
`GET /v1/saved-address` fails and its `PUT` writes the one address over them
all. It does not know the details either, so its `PUT` over an address that has
them leaves the old door's code and coordinates beside the new street. A client
therefore calls `/v1/saved-addresses`, or sends a detail on either route, only
once every replica runs this version, and a rollback past this record after
that risks those customers' saved addresses. A client that knows the single
route alone sees none of the others. **The order's address does not carry the
details**: an order request that includes them is accepted and they are dropped,
so until the order stores them they reach no courier. The saved address is still
a prefill and an input to nothing.

**Amended by [ADR-286](ADR-286-an-orders-address-carries-the-delivery-details-and-an-erasure-clears-them-2504-amending-adr-272.md).**
The order's address carries the details under the same names and rules, and
an erasure clears them with it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
