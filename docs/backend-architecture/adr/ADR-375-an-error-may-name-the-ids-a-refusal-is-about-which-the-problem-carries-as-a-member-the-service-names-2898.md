# ADR-375 — An Error may name the ids a refusal is about, which the problem carries as a member the service names (#2898)

**Decision.** `Error` has an optional `About`, an `ErrorIds` of a member's name
and a list of ids. `ResultExtensions` writes the list into the problem under
that name, beside `code`, and an `Error` with no `About` answers what it did
before ([§10.5](../10-api-gateway.md)). The service chooses the name. Only
`Error.Rule` takes an `About`. Ordering's `order.products_unavailable`,
`order.quantity_off_step` and `order.quantity_below_minor_unit` name the
products they refuse under `products`, wherever they are answered as a problem
([Appendix E.4.3](../appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)).
**Why.** Those three refuse some lines of an order and not others, and the ids
were in the `detail` alone. §10.5 gives that text to a person, so a client that
wanted to mark the lines had to parse prose nobody promised to keep. The BFF's
quote answers with members of its own, and it is due to be retired (#2493),
which would have left a client nothing to read. Ids in the code were refused,
since the code is a metric dimension and its set is closed. So was an open
dictionary of members on `Error`: it would let any handler put any value on the
wire, where a list of ids is all a client needs to find a line. An `Error` typed
to products was refused because the building block knows no domain's words.
**Consequences.** A building block is wider for the sake of three refusals in
one service. The member's name is part of the wire contract and nothing checks
it: one named `code` throws when the problem is built, and one that repeats
another of the problem's own members is caught by review alone. The BFF's
`offStep` also gives each product's unit and step, and `products` does not, so a
client that wants them reads the product. `About` holds a list, and a record
compares a list by reference, so two errors that name equal ids are not equal.
The ids are in the answer twice, in `detail` and in the member, both built from
one list.

**Amended by
[ADR-385](ADR-385-an-error-may-carry-named-text-which-the-problem-carries-as-members-2994-amending-adr-375.md)**:
an `Error` may also carry named strings in `Texts`, each written into the
problem beside `code`. This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
