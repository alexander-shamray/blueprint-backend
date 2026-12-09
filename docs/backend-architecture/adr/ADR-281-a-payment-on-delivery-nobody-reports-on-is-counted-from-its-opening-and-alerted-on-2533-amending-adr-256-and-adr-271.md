# ADR-281 — A payment on delivery nobody reports on is counted from its opening and alerted on (#2533), amending ADR-256 and ADR-271

**Decision.** Payments' worker publishes `payments.collections.overdue`, an
observable gauge on `ReconciliationMetrics`' meter: how many payments are still
`OnDelivery` `ReconciliationOptions.CollectionOverdueAge` after they were
opened. **The age starts at the opening**, `PaymentIntent.CreatedAt`. A payment
whose refusal was reported is not counted, nor is one whose order was cancelled.
It is one number with no label, zero where there are none, read from
`payments.PaymentIntents` by the filtered index `IX_PaymentIntents_OnDelivery`.
An eighth rule beside
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)'s,
`PaymentCollectionOverdue`, is true while the gauge is above zero, with no
`for`, and is a ticket. [§13.6](../13-observability.md) owns its condition and
[§13.9](../13-observability.md) its runbook, which has a game-day script.
**Why.** [ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)
records money collected at a door only when its channel reports it, and no loop
asks: an order delivered and paid whose report never came stays `OnDelivery`,
its goods gone and its money in nobody's record. The gauge is shaped as
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)'s
is, and for the same reasons.

An age from `ShipmentDelivered` was rejected. It would be days where this one is
weeks, but it counts only what was scanned as delivered: a parcel refused and
sent back, lost, or handed over without a scan never starts it, and those are
among the payments nobody reports on. It would also bring Payments a
subscription and a column for one gauge, and leave the payments delivered before
the release with no age at all. An age from `ShipmentDispatched`, which Payments
does consume, needs the column too, misses an order that never left, and gains
no more than the despatch wait. The opening is the one instant Payments holds
for every such payment.

The age is configured, because it is how long the adopter's slowest delivery
takes and how soon its channel reports, and neither is the platform's. The
default is fourteen days: the order saga's despatch wait
([§9.6](../09-messaging.md)), and a week and a half for the parcel and the
report. No measurement is behind it. A refusal is left out because it was
reported and has its `capture_failed` review. A cancelled order is left out
because its intent keeps the status for good and owes nothing, so one would hold
the alert true for ever.
**Consequences.** A collection that was lost is found two weeks after the order
and not two days after the door. A deployment whose deliveries take longer than
the default is told of payments that are not late until it raises the age, and
one that delivers the same day should lower it. A payment refused, taken out
again, then collected with no report is not counted, since the refusal stands;
its review is where that is found. Nor is money collected for a cancelled order
and not reported.

The count says how many and never which, so a second overdue payment raises no
second alert while the first stands, and a channel that has stopped reporting is
seen only once its oldest payment is that old. Nothing in this repository ends
such a payment by hand: the alert stands until the channel reports it collected
or refused, or its order is cancelled. The index keeps a cancelled order's row,
and the read asks `payments.PaymentOrders` about each row past the age. Every
replica of the worker reads the same tables, so the rule takes the highest
reading and not the sum; with the worker down, or its read failing, the gauge is
absent and the rule is quiet, and the failed read is an error line. The
migration adds one index and changes no row.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
