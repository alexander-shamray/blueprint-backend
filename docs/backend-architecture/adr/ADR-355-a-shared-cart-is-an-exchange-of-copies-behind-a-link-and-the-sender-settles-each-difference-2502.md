# ADR-355 — A shared cart is an exchange of copies behind a link, and the sender settles each difference (#2502), amending ADR-020, ADR-137 and ADR-349

**Decision.** A customer shares their cart by a link, whoever holds the link
takes a copy into a cart of their own, and what they changed in it comes back
to the sender, who applies or ignores each difference. No cart ever has two
owners. The contract is
[E.6.21](../appendix-e-reference-domain.md#e621-the-shared-cart)'s.

**What is shared is a snapshot.** A row of `ordering.SharedCarts` keeps the
lines and the currency the cart had, and nothing changes them afterwards. The
codes and the destination are left out, and no answer says whose cart it was.
Prices and availability are never stored: each read works them out again.

**The link carries 256 random bits the server mints**, and the client sends
them in the `X-Shared-Cart` header, never in a path. The read is anonymous, on
a gateway route of its own for that one `GET`. It tells a signed-in sender that
the cart is their own, and tells a link that has expired from one that names
nothing. The answer that holds the token is `no-transform`, as
[ADR-020](ADR-020-the-edge-compresses-over-tls-and-says-so.md) asks.

**A copy is taken by a signed-in customer and replaces their lines.** Their own
currency, codes and destination stay. A cart that holds something is replaced
only where the request says so. The cart then remembers which link it is a copy
of until it is emptied, by its customer or by the order placed from it.

**A return is a list of differences**, one row of `ordering.ReturnedCarts` for a
link and a recipient, judged against the snapshot. Each one settled leaves the
list, and applying it sets the product to what came back in the cart as it is
then. Returning again replaces the list, unless the copy has not changed since
and the row is still kept.

Every write takes the caller's lock
([ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md))
and is `RetrySafety.Convergent`. A return writes a row that is its sender's as
well, under the recipient's lock alone, so it also holds the link's row until it
commits. The sender's erasure deletes their links first, and so waits for it.

`SharedCartOptions.Window` is the one window. A link is good for that long after
it was last shared and is said to have expired for as long again, and a returned
copy waits that long. `AbandonedCartService` deletes both. A customer has at
most `ShareCartHandler.MaxLinks` links, and one more takes the place of the one
nearest its end.

**Why.** A cart with two owners would put a second customer into the lock, the
erasure and the version an order names
([ADR-349](ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)),
and one could order what the other was still editing.

The token is kept as it is, where a visitor's is kept as its hash
([ADR-350](ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)).
That one opens a cart that goes on changing and can be changed with it. This one
shows a snapshot the same row already holds, so a copy of the database gives
away nothing more for holding the token too. Keeping it lets an unchanged cart
answer with the link it has, which is what makes a repeated request harmless. A
hash would leave a second link after each lost answer, and a key would keep the
token in Redis.

Merging the copy into the recipient's cart was rejected. The differences would
then hold everything that was there before, and the sender would be offered the
recipient's own shopping. A visitor who takes a copy signs in first, since a
return has to find the same recipient again.

The differences are against what was shared and not against the sender's cart
now. The sender may have changed it since, and those changes are nobody's
suggestion. The view shows what the cart holds now beside each one.

**Consequences.** Whoever is passed a link can read it, and nothing revokes one
before its window ends but the sender's erasure and their own later links past
the number kept. What it shows is what somebody means to buy, with no name on
it.

A sender sees that a copy came back and not from whom. With one link sent to two
people, they cannot tell the two apart.

An erasure deletes the customer's links, the copies returned to them and those
they returned. A copy somebody took is that person's own cart and stays.

A return is forgotten when its window ends, settled or not. Where the sender has
shared the same cart again meanwhile, the link outlives it, and a recipient who
returns the same copy then offers differences the sender has settled before.

A link whose cart is shared again after a change is another link, and the first
still shows what it showed.

While a release rolls out, the replica before this one has none of these paths:
a reader is answered with a 401 and a customer with a 404. Its erasure leaves
the new rows to their window or to a reissued request. An order it places from
a copy leaves the cart empty and still marked as one, and a return of that
would offer the sender to take everything out; the next copy or emptying
clears the mark.

No chart renders `Ordering:SharedCart:Window`, on
[ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)'s
terms.

**Note, 2026-12-28.** Whether a copy has changed since its last return is judged
by the differences it brings back, which the row keeps as that return had them.
The cart's own instant, compared before, moves with an address, a code or a
currency too, and brought back what the sender had settled.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
