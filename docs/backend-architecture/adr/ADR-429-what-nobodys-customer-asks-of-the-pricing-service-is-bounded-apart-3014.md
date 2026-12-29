# ADR-429 — What nobody's customer asks of the pricing service is bounded apart from what customers ask (#3014), amending ADR-157, ADR-347 and ADR-350

**Decision.** A visitor's cart may hold discount codes and is priced by the deployment's pricing service, as a
customer's is
([ADR-350](ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)).
Two bounds hold what such a caller, who has no account to answer for it, can do with that.

1. **Trying codes.** `PUT /api/v1/visitor-cart/terms` is a gateway route of its own under the limiter
   `visitor-cart-terms`: a fixed window per address, sized by `GatewayRateLimitOptions.VisitorCartTermsPermitLimit`. It
   is the only request that gives a visitor's cart a code. Every other one is priced with the codes already there.
2. **Loading the service.** A quote with no customer goes through `ExternalPricingHop.VisitorClientName`. It has the
   same deadlines and retries as `ExternalPricingHop.ClientName`, a circuit of its own, and at most
   `ExternalPricingHop.VisitorMaxConcurrentCalls` calls open in one replica. Customers' quotes and every reservation
   keep the client they had.

**Why.** Under the `anonymous` window an address could try as many sets of codes a minute as that window admits, and the
answer says which code is wrong. That is a search for a working code, and nobody's account is spent by it. The edge is
where the address is known, and a route is what a limiter attaches to ([§10.3](../10-api-gateway.md#103-rate-limiting)).

One circuit served everybody. A visitor chooses the destination and the codes, so enough of them asking what the service
answers slowly, or fails on, opened it, and then no customer's order could be reserved. The call bound is there because
a circuit opens on failures alone: a service that is slow and still answers would leave visitors holding what it can
serve at once.

Three other answers were rejected. Pricing no code before sign-in would hide the discount from the person it is meant to
persuade. Counting terms under `visitor-cart` would have a visitor who corrects a postal code use up the openings of
everybody behind the same address. Leaving it to the service alone asks each adopter to find the gap first.

**Consequences.** A visitor who changes their terms more often than the window admits gets §10.3's 429 and may still
change the cart's lines. People behind one address share the count, as they share the other two.

The limit slows a search and does not end one, since a caller with many addresses has as many counts. So a code that is
worth something must be too long to guess, or the service must count its own refusals, and [the
protocol](../../protocols/pricing-v1.yaml) says so.

Past the call bound, or with the circuit open, a visitor's cart is shown at what its goods cost, as with a service that
is down. Signed-in customers' quotes still share a circuit with reservations: they have an account and the
`authenticated` budget, and a customer who cannot be quoted cannot place an order either.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
