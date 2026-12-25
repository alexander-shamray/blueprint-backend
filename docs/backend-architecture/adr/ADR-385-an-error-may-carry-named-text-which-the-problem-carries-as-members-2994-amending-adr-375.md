# ADR-385 — An Error may carry named text a refusal turns on, which the problem carries as members (#2994), amending ADR-375

**Decision.** `Error` has `Texts`, a list of `ErrorText`, a member's name and a
string value, empty unless the refusal turns on one. `ResultExtensions` writes
each into the problem under its name, beside `code`
([§10.5](../10-api-gateway.md)). The service chooses the names. Ordering's
`order.code_refused` carries `refusedCode` and `reason`, `order.code_unknown`
carries `refusedCode`, and a cart's `problem` carries both under the same names
([Appendix E.4.3](../appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)).
**Why.** A pricing service says why it refuses a code in an open code a client
may have words for, and Ordering passed it on inside `detail` alone, which §10.5
gives to a person. A client had to parse a sentence nobody promised to keep.
[ADR-375](ADR-375-an-error-may-name-the-ids-a-refusal-is-about-which-the-problem-carries-as-a-member-the-service-names-2898.md)
let a refusal carry ids and nothing else, and neither value is an id. The reason
in `code` was refused, since the code is a metric dimension and its set is
closed. So was a dictionary of objects, which ADR-375 refused and this does not
reopen: a value here is one string. Two named properties for a refused code were
refused because the building block knows no domain's words.
**Consequences.** A handler may now put any string on the wire under any name,
so what keeps a secret or a stranger's text out of it is review. The values are
in `detail` too, built from the same arguments. A name that repeats `code` or an
`About` member throws when the problem is built, and one that repeats another of
the problem's own members is caught by review alone. A record compares a list by
reference, so two errors that carry equal texts are not equal. `refusedCode` is
not `code`, which a client would have guessed, because `code` is taken.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
