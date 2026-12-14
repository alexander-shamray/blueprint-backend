# ADR-104 — An operator may switch off Notifications, Shipping and Privacy for a bound, and no other service

**Decision.** A service is classified by what its absence costs, and an
operator switches off only a service the classification permits, for no longer
than the bound it names. The bound is a symbol, never a value.

| Service | May be off | Bound | Degraded while off |
|---|---|---|---|
| Notifications | Yes | Less than `PrivacyOptions.CompletionSlo` | Mail goes out late; each open erasure request waits for its completion |
| Shipping | Yes | The lesser of `OrderFulfilmentSaga.DespatchTimeoutDelay` and `PrivacyOptions.CompletionSlo` | Confirmed orders wait for despatch, and past the first bound the saga raises `FlagOrderForReview` for each; open erasure requests wait for its completion |
| Privacy | Yes | Less than `PrivacyOptions.CompletionSlo` | Open erasure requests wait, each due `CompletionSlo` after it was raised |
| Payments | No | — | `PaymentTimeout` cancels orders awaiting a verdict |
| Inventory | No | — | `StockTimeout` cancels orders awaiting a reservation |
| Ordering | No | — | No order is placed, confirmed or advanced; the saga itself is down |
| Catalog | No | — | The BFF's checkout quote fails, so no customer can check out; Ordering still prices from its projection, which goes stale |

Suspending a service stops its consumers and its workers and leaves its
migrations, its outbox and its broker queues in place, so that nothing it was
sent is lost. A bound counts from the oldest order or request already waiting
when the service stops, not from the stop, so the time left is the bound less
that age. A suspension longer than the time left is an incident to be declared,
not an operation to be extended.
**Why.** [§9.7](../09-messaging.md)'s third rule asks for a fallback decided in
advance, and [§9.8](../09-messaging.md)'s *Consumer down* row says only that
messages wait. Which services may be stopped on purpose, and for how long, was
readable only from the saga's timeouts and each service's code, and an operator
would have worked it out in the incident. The classes are not a preference:
Notifications publishes no event an order waits on and has no caller, so late
mail is the whole cost to an order, and its one other duty is the erasure
completion it owes Privacy, as a responder
([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)),
which Shipping owes too. Each bound cites the
deadline another component already owns rather than restating it, and the other
four services are the order's own path or the customer's way onto it:
the saga's timeouts turn a stop of Payments or Inventory into cancelled
orders, Ordering is the saga's host, and Catalog's absence ends the BFF's
quote, the one synchronous hop
([§9.7](../09-messaging.md)), although no write waits on it.
**Consequences.** The table is a second statement of what each service's
absence does, and a new service, or a new timeout in the saga, must be placed in
it or the operator is back to reading code. Nothing here makes a suspension
possible: the Helm switch, the runtime kill switch and the gateway's route-level
503 are separate decisions that cite this one, and until they land an operator
stops a service with the tools they already have. Four of seven services may
never be stopped, which means a fault in one of them is repaired in place under
load, not by switching it off while someone thinks.

**Amended by
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)**,
which gives Notifications a caller: while the host serving its registration
method is down, a device's registration fails until the app's next start,
beside the late mail the table names. A suspension that scales that host down
fails registrations. ADR-113's switch, which stops only endpoints and loops,
leaves the method serving, and so does ADR-116's, which switches gateway
routes off, since no gateway route reaches it. The pricing hop is no longer
the BFF's one synchronous hop, as the Why calls it.

**Amended by
[ADR-118](ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)**,
which serves registrations and preferences from a host of their own whose
chart refuses `suspended`. Switching Notifications off suspends the worker
alone, so a registration no longer fails while it is off. The note above,
where a suspension scales the serving host down, holds only if the worker
serves the method, which ADR-118 did not choose.

**Amended by
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)**,
which classes Payments' worker host, a chart of its own, as one an operator
may switch off, in a row of this table's shape that is read with it. The
row for Payments stands for its API, and "four of seven services may never
be stopped" counts services, not hosts.

**Amended by
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)**,
which gives a client a quote from Ordering, on the prices Ordering keeps.
Catalog's absence ends the BFF's quote alone, so a customer whose client asks
Ordering can still check out, on prices that go stale. Catalog's class stands:
it may not be switched off.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
