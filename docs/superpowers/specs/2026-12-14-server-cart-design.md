# A cart held on the server — design

Date: 2026-12-14. Status: decided by the owner on 2026-12-08 on issue #2501,
which places the cart inside Ordering and asks for this design and the code
with no separate approval. Frozen at write time; where this document and the
blueprint disagree, the blueprint wins. The decision is recorded as
[ADR-349](../../backend-architecture/adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md).

It takes up one non-goal of
[`2026-12-04-order-amounts-and-receipts-design.md`](2026-12-04-order-amounts-and-receipts-design.md):
a basket held on the server.

## 1. Intent

A client holds the basket today. It is lost with the browser, it differs
between a customer's devices, and nothing says what it costs until the client
asks for a quote. This design keeps it in Ordering, so that what the customer
is shown and what they are charged come from one computation, and so that an
order can say which basket it was placed from.

## 2. Goals and non-goals

**Goals.**

1. One cart for a signed-in customer and one for an anonymous visitor, the
   second folded into the first at sign-in.
2. Each change answers with the whole view: lines, whether each can be
   ordered, charges, discounts, totals and a version.
3. An order can name the version it was placed from, and is told what changed
   when that version is stale.
4. A cart nobody returns to is deleted, and so is an erased customer's.

**Non-goals.**

- Holding stock for a cart. Stock is reserved for an order.
- Several carts for one customer, saved lists and shared carts.
- Telling a customer about a cart they left. That is marketing, and needs a
  consent this platform does not ask for here.
- Choosing a delivery window or a way to pay in the cart.

## 3. Where it lives

§3.3 asks for four criteria, all of them, before a service is split off.
ADR-349 argues them and finds that two fail: the order needs the cart inside
its own transaction, and no set of events and queries can check a version for a
transaction about to commit. Two other homes were considered:

- **`Web.Bff`**, which keeps saved addresses. It would price with a copy of
  Ordering's computation, and the check of a version would cross the network.
- **Redis, behind either host.** A cart outlives an evicted key, and an
  erasure must be able to count what it deleted.

## 4. The signed-in customer's cart

This is the first part, and the pull request that adds this file carries it
whole. ADR-349 records it and appendix E.6.17 is its contract, so it is not
repeated here.

## 5. The anonymous visitor's cart

This is the second part, not built. Four points of it are settled here, so that
the first part leaves room for them.

1. **A cart of its own kind.** A visitor has no customer id, and
   `ordering.Carts` is keyed by one. The visitor's cart is a second table with
   the same columns under another key, so that no row in the first is ever
   somebody unknown. The rules are `Cart`'s, shared.
2. **A secret names it.** The server mints a random token of 256 bits on the
   first change and returns it once. The client sends it back in a header and
   never in a path, where a log would keep it. The table stores its SHA-256
   hash. An unknown token and none at all are answered alike, with an empty
   cart.
3. **A public write route.** The gateway carries it under `anonymous`, for
   the authorisation and for the limiter, which is per address. The view
   answers no more than the public catalogue does. The pricing step is told
   no customer, as it already is for a caller who is none. The number of
   carts one address may open in a window is bounded, since each is a row.
4. **A shorter window**, an option beside the customer's, because a visitor's
   token is lost with the browser.

## 6. Merging at sign-in

The client calls one route under the customer's own authority, with the
visitor's token in the header. In one transaction, under the customer's lock:

- a product in both carts takes the larger quantity, not the sum, so a repeat
  after a lost reply changes nothing, and a customer who filled the same
  basket on two devices does not get it twice;
- a product only the visitor had is appended, until the cart is full, and the
  answer names each one left out;
- the customer's currency and destination win where they have them, and the
  codes are both carts', each once;
- the visitor's cart is deleted, and its token names nothing from then on.

## 7. Expiry and erasure

A customer's cart is deleted after a window counted from its last change, and
by an erasure. A visitor's has a window alone: nothing connects it to a person
the platform could be asked about, until the merge deletes it.

## 8. Delivery

| Part | Holds |
|---|---|
| 1 | The signed-in cart: the module, its routes, the view, the order's `cartVersion`, expiry and erasure |
| 2 | The visitor's cart: its table, its token, the public route with its limits, and its window |
| 3 | The merge at sign-in |

## 9. Risks

- A pricing service is asked on every change of a cart, far more often than
  it is asked for orders. An adopter sizes theirs for it.
- `available` is easily read as "in stock". The contract says it is not.
- A public write route is something to flood. Part 2 does not land without its
  limits.
