# ADR-401 — A despatch that finds no saga still ships its order (#3004)

**Decision.** A `ShipmentDispatched` that correlates to no instance of the
fulfilment saga is applied rather than discarded: its missing-instance policy
sends the `MarkOrderShipped` the instance would have sent, through the consume
context, so the send is staged in the endpoint's outbox
([ADR-032](ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)).
It starts no instance and clears no review row. The order's own state decides,
as it does for the same command from a live saga: one waiting for its despatch
ships, one cancelled or already shipped refuses, and one not yet confirmed has
the command retried and then faulted
([§9.8](../09-messaging.md#98-failure-handling)).
**Why.** The confirmation and despatch timeouts raise a review and end the saga,
and the order lives on: a person confirms it or expedites the parcel, and the
despatch then arrives with nobody waiting for it. MassTransit's default consumed
it in silence, so the order never read `Shipped`, and an order whose parcel had
left could still be cancelled. The default is for an arrival that asks nothing
more of the saga ([§9.6](../09-messaging.md#96-the-order-fulfilment-saga)), and
this one does. A fault was declined: it pages a person to do by hand what the
event already says, on the path the runbook tells them to take. A consumer of
its own, off the saga's queue, was declined too: it would run beside a live saga
that sends the same command, and add a queue for the few orders without one. So
was keeping the instance alive past its timeout, since the wait would then have
no bound.
**Consequences.** The saga's endpoint now acts for an order it holds no state
for, so a despatch of an order Ordering does not know costs a command that is
refused and counted as a domain rejection, where it used to vanish. So does a
despatch published twice under two ids once the saga has ended. A parcel that
left for an order cancelled in the meantime is refused and counted the same way,
and still raises no review: the missing-instance policy cannot see the order's
status, and #3041 holds that case. The review row that ended the saga stays
until a person deletes it.

**Amended by
[ADR-437](ADR-437-a-despatch-of-a-cancelled-order-is-a-review-3041-amending-adr-401.md)**:
a cancelled order does not refuse the command, but raises a review.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
