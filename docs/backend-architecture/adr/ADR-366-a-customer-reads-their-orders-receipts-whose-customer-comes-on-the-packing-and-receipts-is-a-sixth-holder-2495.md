# ADR-366 — A customer reads their order's receipts, whose customer comes on the packing, and Receipts is a sixth holder (#2495), amending ADR-092, ADR-120, ADR-354 and ADR-357

**Decision.** `GET /v1/receipts/{orderId}` answers an order's receipts to the
order's own customer, and to staff who hold `receipts:admin`. An order that is
somebody else's, unknown, not packed yet or erased is one 404 to a customer
([§11.4](../11-identity-authorization.md)), and to staff only an unknown one is.
A packed order that is owed none yet is 200 with an empty list. Only staff read
why a receipt was refused, and the answer is `no-store`. Its wire contract is
[Appendix E.6.22](../appendix-e-reference-domain.md#e622-an-orders-receipts).

**One route, `authenticated` at the edge.** Receipts reads the permission
itself, since the same route serves a customer, who holds none.

**The customer comes on the packing.** `OrderPacked` in version 2 gains an
optional `CustomerId`, and Receipts keeps it on `receipts.Orders` with the
event's `ErasedUnder`.

**Receipts is a holder.** It answers `PersonalDataDeleteRequested` as
`receipts`, on `receipts-privacy`. Its step sets the customer to the empty id,
empties the request ids and keeps the order with its receipts. An order placed
under the request being run is left
([ADR-099](ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md)),
and a packing recorded after an erasure asks Receipts' own audit rows
([ADR-097](ADR-097-a-holder-that-writes-from-a-feed-asks-its-own-erasure-rows-after-it-writes.md)).

**The customer is told, twice.** Notifications sends a notice for each
`ReceiptIssued`, on the topic `receipt-issued`, which names the order and
nothing that verifies the receipt. The BFF keeps the newest receipt's instant
and shows it as `receiptIssuedAt` on the order's detail. Each takes the event on
a queue of its own, which no replica of the release before listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).

**Why.** A receipt is the customer's, and until now only an operator with a
database login could read one. The id has to be in Receipts for the check to be
made there. Asking Ordering on each read would spend the one synchronous hop a
request has
([ADR-017](ADR-017-one-synchronous-hop.md))
and take the receipts down with Ordering.

`OrderPlaced` names the customer already. Receipts would then keep a row for
every order placed, most of which never owe it anything, and would have to join
two events that arrive in either order. No receipt is due before the packing, so
the customer arrives with it in time.

Two routes, one for customers and one for staff, would give the edge a policy to
apply. They would also give one question two addresses, and Receipts would still
have to check the owner on the first.

Erasure anonymises rather than deletes because the law that requires a receipt
requires its seller to keep it. What the row holds after that is money and goods
under an order's id.

The BFF keeps one instant and not a list. The list is Receipts' to answer, and a
copy would be a second place to show a receipt that a refund has since followed.

**Consequences.** An order packed by the release before names no customer, and
so does one an older replica of Receipts recorded during the rollout. Its
customer reads 404 for good, and staff read it as any other.

The customer's id is now in one more database, and a request that Privacy raised
before this release does not wait for Receipts
([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)).
A deployment adds `receipts` to `privacy.responders` once every replica of
Receipts answers. Added before one has bound `receipts-privacy`, a request is
broadcast to nobody there, goes overdue and closes only once an operator
reissues it.

The reference values are to require `receipt-issued/email`, as they do every
other order event's mail. They do not yet. An image older than this release
refuses a pair it does not know, so the line lands once the images that know it
are published
([ADR-331](ADR-331-a-compose-model-starts-on-the-images-already-published-and-a-smoke-leg-holds-it-2720.md)).
Until then a customer may switch that mail off. A deployment follows the same
order, and takes the BFF before Notifications' API, since an older BFF answers
the preferences read 500 on a topic it does not know.

The 404 cannot tell a customer that their receipts exist but their order is too
old to say whose it is.

A rebuild of the BFF's projection reads Receipts' outbox too. A deployment that
does not run Receipts leaves that connection out, and `tools/bff-replay` says
which publisher it did not read.

`receipts:admin` is granted to no login of the local realm, on the terms
`orders:admin` is: it overrides an ownership check
([§14.1](../14-local-development.md)).

**Note, 2026-12-23.** The images that know `receipt-issued` are published, so
the reference values now require `receipt-issued/email`, and a customer of a
deployment that takes them may not switch that mail off.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
