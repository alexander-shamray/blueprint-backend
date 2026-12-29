# ADR-350 — A visitor's cart is named by a secret its client holds, opened under a limit of its own and merged into the customer's at sign-in (#2501), amending ADR-020, ADR-058, ADR-157 and ADR-349

**Decision.** Ordering keeps the cart of a caller who has not signed in, in a
table of its own, `ordering.VisitorCarts`, with the columns of
`ordering.Carts` and the rules of `CartState`, which both kinds of cart share.
The row is keyed by the SHA-256 hash of a token of 256 random bits that the
server mints. The contract is
[E.6.18](../appendix-e-reference-domain.md#e618-the-visitors-cart)'s.

A `POST` with the first product opens a cart and answers its token, once. The
client sends it back in the `X-Visitor-Cart` header and never in a path. No
other route makes a row. An unknown token and none at all are answered alike:
a read, a removal and an emptying with an empty cart, and a change that would
need one with a 404, `cart.not_found`. Two changes of one cart run one after
the other, since each locks its row.

The routes are anonymous at the edge and at the service. Opening has a gateway
route and a limiter policy of its own, `visitor-cart`, a fixed window per
address ([§10.3](../10-api-gateway.md)); the other requests ride the
`anonymous` policy, as the public catalogue does. The answers are `no-store`,
and the one that holds the token is `no-transform` too, as
[ADR-020](ADR-020-the-edge-compresses-over-tls-and-says-so.md) asks of a body
with a secret in it.
The pricing step is told no customer, even where the caller is one.
`AbandonedCartService` deletes a visitor's cart nobody has changed for
`CartOptions.VisitorAbandonedAfter`, which is shorter than a customer's.

`POST /v1/cart/merge`, under the customer's own authority and with the
visitor's token in the header, folds one into the other in one transaction,
under the customer's lock
([ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md)).
A product in both takes the larger quantity. One only the visitor had is
appended until the cart is full. The customer's currency and destination win
where they have them, and the codes are both carts', each once, up to what an
order may carry. The answer names each product and code left out. The visitor's
cart is deleted.

Opening is declared `RetrySafety.Expiring`, a third kind beside
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)'s
two: a repeat makes another of what the first made, which only its lost answer
named and a window deletes. `WriteEndpointRule` admits it on an anonymous
endpoint alone.

**Why.** A row of `ordering.Carts` is somebody's, and an erasure, an order and
a lock are all named by whose it is. A visitor has no such name, so a nullable
customer on that table would put a case that cannot happen into each of them.

The token is a secret because it is the only proof the caller has. It is in a
header because a path is written to access logs, traces and a browser's
history. The table keeps the hash, so a copy of the database opens nobody's
cart. The hash has no salt and no work factor: there is nothing to guess in 256
random bits.

The design had the first change open the cart, whichever change it was. The
edge could then not tell a change that makes a row from one that does not,
since a token it has never seen looks like any other, and the limit on rows
would have been the limit on all requests. One route that opens is one route to
count.

A key is not an answer to a repeated opening. Every anonymous caller claims
under one subject ([§8.5](../08-caching-redis.md)), and a replayed answer would
keep the token in Redis. `Convergent` would be false, since the second opening
leaves a second row.

The larger quantity and not the sum, because a customer who filled one basket
on two devices would get it twice. A repeat of a merge finds no visitor's cart
and changes nothing.

**Consequences.** Anybody can write to this platform's database. What bounds
it is the window per address, a cart's own size and the days an untouched one is
kept, and each gateway replica counts for itself. People behind one address
share its count, so an office or a mobile network may be told to wait.

Where a deployment has an external pricing service, anonymous callers make it
work, at each view of a cart that names a destination.

A token lost is a cart lost: the platform can find neither the cart from the
person nor the person from the cart. So a customer's erasure deletes no
visitor's cart, and one never merged lasts until its window ends.

A merge whose answer is lost has still happened. The repeat answers with the
cart, and no longer says what was left out. The merge is `Convergent` all the
same: the state is the first one's, and what the repeat omits is a notice.

Whoever holds a token can merge the cart into their own, as they could read it.
The destination in it, a postal code and a city, goes with it.

While a release rolls out, the replica before this one has none of these paths.
It answers a visitor with a 401, as [§11.4](../11-identity-authorization.md)
has it for an anonymous caller, and a customer's merge with a 404.

No chart renders `Ordering:Cart:VisitorAbandonedAfter`, on
[ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)'s
terms.

**Amended by [ADR-429](ADR-429-what-nobodys-customer-asks-of-the-pricing-service-is-bounded-apart-3014.md)**:
a change of a visitor's cart's terms has a limit of its own at the edge, since
each may try a discount code.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
