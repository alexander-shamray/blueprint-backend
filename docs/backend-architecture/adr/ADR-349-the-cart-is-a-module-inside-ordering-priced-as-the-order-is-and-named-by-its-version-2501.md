# ADR-349 — The cart is a module inside Ordering, priced by the order's own code and named by its version when an order is placed (#2501), amending ADR-137 and ADR-347

**Decision.** Ordering keeps a signed-in customer's cart: one row of
`ordering.Carts`, keyed by the customer's id, with the lines, the codes they
typed, the currency they are shown and, once they name one, a destination of
postal code, city and country. It is a module of Ordering and not a service of
its own. The contract is
[E.6.17](../appendix-e-reference-domain.md#e617-the-cart)'s.

The row holds no price. Every change answers with the whole view, and
`GetCartHandler` prices it as it stands with `OrderPricer`, the code that
quotes and places an order
([ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)).
A line no order would take says why and is in no figure. Where the pricing
step refuses or does not answer, the figures are the goods' alone and the view
says what was refused. The step may now be asked about goods with no
destination. The external one then answers `order.destination_needed` and calls
nobody, since its protocol requires one
([ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)).

A version moves with every change that alters the cart and with nothing else.
`PlaceOrder` may carry one as `cartVersion`. It is refused as
`order.cart_changed`, naming each line that differs, unless the cart is at that
version and holds exactly the order's products and quantities. An order placed
empties that cart in its own transaction, and the row stays, so that the next
cart's versions go on from this one's. An order that names no version leaves
the cart alone.

Every change of a cart takes the lock
[ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md)
gives a placement and an erasure. An erasure deletes the row and counts it. A
cart nobody has changed for `CartOptions.AbandonedAfter` is deleted by
`AbandonedCartService`.

**Why.** [§3.3](../03-bounded-contexts.md) asks for all four of its criteria
before a service is split off, and two fail. The first does: the order needs
the cart in its own transaction, to check that it has not moved and to empty
it. The fourth does: an interface of events and a small query cannot say
"still at version 7" to an order that is about to commit. A service apart would
also price with a copy of `OrderPricer`, or ask Ordering on every change, which
is the disagreement between the cart's total and the order's that ADR-345
ended. The second criterion is arguable, since a cart is written more often
than an order, and the third holds of any module.

`Cart` is not an aggregate root. [§2.3](../02-architecture-at-a-glance.md)'s
third principle allows a transaction one root, and an order placed from a cart
changes both. Emptying it after the commit, as a reaction to the order's event,
leaves a moment in which a second submission, under a key of its own, finds the
cart unmoved and places the order twice. So the cart is a table beside the
aggregate, as `OrderReviews` is ([§6.3](../06-cqrs.md)), with its few rules on
its own type and, unlike that one, a repository, since a change loads it whole
and the unit of work must track it, an exception [§5.6](../05-tactical-ddd.md)
names. Its lines and codes are JSON in that one row, because they are read and
written whole and nothing queries into them.

The version alone would not do. A client may send items that are not the
cart's, and an order of those would empty a cart nobody ordered.

Reads ask for `orders:write` as changes do, because a cart holds what that
caller is about to place. The tip is not kept: it is said at the checkout, about
one order.

**Consequences.** Ordering holds more personal data, what a customer looked at
and roughly where they live, on a row that is no record of anything and is
deleted where an order is anonymised. A cart made after an erasure, on a token
still valid, is a new row of the customer's own making. A reissue deletes it too
while that request is open, and after the close only the window or another
request does
([ADR-139](ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md)).
The window counts from the last change and not from a read, so a customer who
only looks at a cart for that long loses it.

A line is `available` on what Ordering knows: a price, no suspension and the
step. Stock is Inventory's, asked for when the order is placed
([§9.6](../09-messaging.md)), so a cart whose every line is `available` can
still become an order that is cancelled for want of stock.

In a deployment with an external pricing service, a cart that has a destination
and an available line asks that service at each change and at each read. Its
sizing turns on carts rather than orders, and it hears a customer's destination
and codes before they order anything. The order is priced before its cart is
compared, so one that is both stale and unpriceable is told the second.

One customer's changes wait for one another, and for their own order.

While a release rolls out, the replica before this one knows neither the routes
nor the table. It answers the cart's paths with a 404, ignores a `cartVersion`
and places the order without reading the cart, and reports an erasure done
while the subject's cart stands. Such a request closes as any other does, so
the cart stays until the window, or another request, deletes it.

No chart renders `Ordering:Cart:AbandonedAfter`, which has a default in code
([ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)).
An anonymous visitor has no cart yet, and nothing merges one at sign-in:
[#2501](https://github.com/alexander-shamray/blueprint-backend/issues/2501)
stays open for both, and [the
design](../../superpowers/specs/2026-12-14-server-cart-design.md) says how.

**Amended by [ADR-350](ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)**:
an anonymous visitor has a cart too, in a table of its own, and it is merged
into the customer's at sign-in.

**Amended by [ADR-355](ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)**:
a cart may be a copy of one another customer shared, and says so until it is
emptied. It is still its own customer's alone.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
