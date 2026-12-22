# ADR-353 — Ordering derives what a customer buys regularly from their own orders, and they may switch it off (#2510), amending ADR-137

**Decision.** Ordering keeps, for each customer, the products they buy again
and again: on how many days each was bought, when last and how much, and an
estimate of when it runs out. It is a module of Ordering, as
[ADR-349](ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)'s
cart is, in two tables: `ordering.RegularPurchases`, a row per customer and
product, and `ordering.RegularPurchaseOptOuts`. The contract is
[E.6.20](../appendix-e-reference-domain.md#e620-what-a-customer-buys-regularly)'s.

A profile is derived whole, never moved by a step. When an order is confirmed,
amended or cancelled, `RegularPurchaseProjection` has `RegularPurchaseProfiler`
read the customer's confirmed orders placed within
`RegularPurchaseOptions.Window` and replace every row. The event says only
which order: the customer is the one the order's row names now, and an erased
order names nobody. One UTC day's orders are one purchase, and a line counts at
what it holds now, so a product packed in place of another is the one that
counts.

A product bought on `RegularPurchaseOptions.MinPurchaseDays` days is a regular
one. What was bought before the last purchase lasted from the first to the
last, so the last is taken to last in the same proportion to its quantity, and
never longer than the window. A profile holds no more than
`RegularPurchaseProfiler.MaxProducts` of them, the latest bought, which is a
cart's own bound.

It is computed for everyone, by the owner's decision on
[#2510](https://github.com/alexander-shamray/blueprint-backend/issues/2510). A
customer may switch it off, which deletes their rows in the same transaction
and keeps the choice; switching it on derives them again at once. Their erasure
deletes the rows and the choice, and counts both. A choice made under the
request being run stays, on
[ADR-099](ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md)'s
argument: a reissue would otherwise switch the profile back on.
`ForgottenPurchaseService` deletes a product not bought for the window.

`POST /v1/cart/running-out` puts what is running out in the customer's cart, at
the quantity bought last. It adds only a product the cart does not hold, so a
repeat adds nothing and no quantity the customer chose is changed.

A derivation, the switch and the cart's fill each take the customer's lock
[ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md)
gives a placement and an erasure.

**Why.** Ordering owns the orders and the cart, so nothing new has to leave it,
and one hold of the customer's lock covers reading the profile and filling the
cart. The BFF keeps a copy
of a buyer's orders
([ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)), but
the cart is not its, so a profile there would ask Ordering at every fill.

Counting each event as it came would be cheaper and wrong. The local lane is
unordered and delivers at least once ([§9.4](../09-messaging.md)), an amendment
changes what was bought and a cancellation takes it back, so a counter would
need a record of every order it had counted. Read afresh, a late event, a
repeated one and one that arrives after an erasure all write what the orders
say now.

Under the lock, a derivation is wholly before an erasure, which deletes what it
wrote, or wholly after one, when it finds only the orders the erasure spared,
which the customer placed under the request. The profile needs no check of the
audit rows for that reason
([ADR-097](ADR-097-a-holder-that-writes-from-a-feed-asks-its-own-erasure-rows-after-it-writes.md)).

The estimate is a mean and not a model, so that a customer who asks why can be
told: so much lasted so long. It is read with three words rather than as a date
alone, because what matters is whether to act. A product overdue by more than
its usual interval is `lapsed` and not added to a cart, since its customer has
stopped buying it or buys it elsewhere.

Reads ask for `orders:write`, as the cart's do.

**Consequences.** This is a profile of a person, made without asking them, and
whether the law of a given country allows that without consent was not checked.
An adopter checks it before they deploy; no setting turns it off for everyone,
and the customer's own switch is all there is. The rows join
[the map](../../personal-data.md).

Each confirmed, amended or cancelled order costs a seek of its customer's
orders and a read of the lines of at most `SqlRegularPurchaseStore.MaxOrders` of
them, the newest, and holds that customer's lock while it runs. Past that number
the older orders are not counted. The seek is by customer alone, so it grows
with their history; an index that would stop it at the window is a write on
every order, and waits for a customer who needs it.

Nothing is derived for a customer until an order of theirs is next confirmed,
amended or cancelled, or they switch the profile on, so one who was here before
this release starts with no profile, though the orders it needs are there. A
change of an option reaches a customer the same way, with two exceptions: each
read applies `RegularPurchaseOptions.RunningOutAhead`, and the next pass of
`ForgottenPurchaseService` applies a shorter window.

A mean knows no season, no second household and no holiday, and a product
bought at another shop looks like one that lasted longer.

While a release rolls out, the replica before this one answers the new routes
with a 404 and an erasure it runs leaves the rows standing. An event it takes
from the local lane is not derived, and the customer's next one makes good.
Rows an old replica's erasure left are deleted by a reissue or by the window; a
choice it left, by a reissue or by the customer switching the profile on.

No chart renders the `Ordering:RegularPurchases` keys, which have defaults in
code
([ADR-343](ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)).
Nobody is reminded yet and the assistant does not read a profile: #2510 stays
open for both, and
[the design](../../superpowers/specs/2026-12-15-regular-purchases-design.md)
says how.

**Amended by [ADR-364](ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)**,
which reminds a customer who asks for it. Beside the profile Ordering keeps when
each customer is next due a reminder and what they were reminded of, deleted
wherever the profile is.

**Amended by
[ADR-365](ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)**,
under which the assistant reads the profile when its customer asks, as that
customer, so the profile may reach the model provider. Switching it off leaves
the assistant nothing to read.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
