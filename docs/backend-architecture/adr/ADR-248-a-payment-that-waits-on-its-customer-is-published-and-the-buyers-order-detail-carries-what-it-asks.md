# ADR-248 — A payment that waits on its customer is published, and the buyer's order detail carries what it asks, amending ADR-051 and ADR-235

**Decision.** When the answer to Start asks for the customer and
`PaymentIntent.RequireAction` records it, the intent raises
`PaymentActionRequiredDomainEvent`, and Payments publishes
`PaymentActionRequired` in `Common.Contracts.Payments.V1`: the order's id, the
action's kind and its expiry, and never its value. An intent records at most one
action, so the event is raised once per payment. `Web.Bff` consumes it on
`bff-order-events`, partitioned by order as
[ADR-177](ADR-177-the-bffs-order-events-run-one-order-at-a-time-in-the-host-1625.md)
partitions the other order events, and keeps the kind and the expiry on the
order's row, each set once, as [§10.7](../10-api-gateway.md) has every column of
the projection. The detail route, and with it the order's event stream
([ADR-108](ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md)),
carries them as `paymentAction` while the order is `placed` and no authorisation
is recorded. A kind other than `redirect` or `display` is dropped as a value
that cannot fit, and the schema refuses one. The client reads the value itself
from `GET /v1/payments/{orderId}/action`, which
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
keeps the one place it is served.
**Why.** ADR-235 left a waiting customer with no signal, because
[§3.2](../03-bounded-contexts.md)'s table closes in both directions and no
service consumed an event, so a client could only poll the action read. Of the
two consumers #2335 offered, the order stream is the one that tells a waiting
client at once: the client that placed the order is the one holding its stream,
and a redirect or a code is acted on in that session. A notice from
Notifications would need a topic in
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)'s
consent journal, a template per channel and locale, and a rule for a payment
that resolved before the notice was sent, to reach a customer who has left; it
can be added later as a second consumer of the same event.
**Consequences.** The list route does not carry the action: its two columns are
the detail's alone, so `IX_Orders_Owned` covers the list unchanged, and a
waiting order reads `placed` in the list as any other does. The expiry is the
provider's and the read does not hide an action past it, because the row's
`asOf` moves only on a write: an expired action stays on the detail until the
order moves, the client compares `expiresAt` with its own clock, and the action
read answers 404 by then. The event carries no customer, as no payment event
does, so it is attributed by the row an Ordering event created, as the others
are, and `tools/bff-replay` replays it as one of
[ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)'s events,
now nine. No email or push is sent, so a customer who closed the client learns
of the payment only when it ends, as before.

**Amended by
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)**:
`tools/bff-replay` replays `PaymentCaptured` too, so "now nine" above is
ten.

**Amended by [ADR-415](ADR-415-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
a re-priced order has a later attempt at its payment, whose action replaces the earlier one's, and a re-pricing clears
the action of an attempt before its own.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
