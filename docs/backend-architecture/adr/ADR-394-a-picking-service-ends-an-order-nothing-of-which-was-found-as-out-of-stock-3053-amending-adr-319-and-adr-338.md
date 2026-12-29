# ADR-394 — A picking service ends an order nothing of which was found, as out of stock (#3053), amending ADR-319 and ADR-338

**Decision.** Ordering takes a third command on `ordering-picking-commands`,
`Ordering.V2.CancelUnfilledOrder`, which carries an order id and nothing else.
`Order.CancelUnfilled` ends the order from the states in which an amendment is
taken: the command is retried while the order awaits stock or payment, applied
while it is `Confirmed`, and refused once it is packed or while a proposal
waits for the customer. On a cancelled order it changes nothing, whoever
cancelled it. The cancellation is recorded as `out_of_stock` with the origin
`workflow`, so the buyer reads the status `out_of_stock`
([E.6.10](../appendix-e-reference-domain.md)) and Notifications' phrase for
that reason. An amendment that leaves every line at zero is still refused.
Where
[ADR-338](ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)
says the queue takes the two commands and nothing else, read: three.
**Why.** A picking service could take every line to zero but the last. Where
that one was missing too it had nothing to send, and the order stayed
confirmed, its money held, until its buyer or a person with `orders:admin`
cancelled it. `CancelOrder` on this queue was declined: it carries a reason,
and an outside account could then have stated `payment_declined` of an order
that was paid for, the false claim
[ADR-087](ADR-087-a-caller-cancels-an-order-only-as-a-customer-request.md)
refuses a caller. A command that means one thing needs no reason. An
`AmendOrder` at zero read as a cancellation was declined too, since a sender's
mistake in its quantities would then end the order, where today it is refused.
The reason is one that exists because it is the fact: the goods were not
there. A code of its own would have reached a buyer as a bare `cancelled` until
the BFF knew it and as the generic phrase until each deployment's templates
did. The origin is the workflow's because the BFF shows a cancellation of any
other as the customer's own, a bare `cancelled` whatever its reason.
**Consequences.** An account granted the queue may now end any confirmed order
that is not yet packed, and not only change it; the lines are not checked, so
its word that nothing was found is taken as it is. `orders.cancelled` counts
these under `out_of_stock` beside the reservations that failed, and nothing in
the event tells the two apart. Inventory releases the whole reservation, so
stock nobody could find is available again until somebody corrects the count,
as it is for a line amended to zero. The saga still raises
`cancelled_after_confirmation` for a person, as for every cancellation of a
confirmed order; one whose saga has already ended is discarded there without a
fault, where a customer's would fault, and the row that ended it is what a
person has. With the packing step off no order waits in `Confirmed`, so the
command is refused as an amendment is. A picking service sends it only to an
Ordering that has this release: an older one parks it in
`ordering-picking-commands_skipped`. Staff who pack over HTTP have no such
route, and cancel as before.

**Amended by
[ADR-433](ADR-433-a-picking-service-says-which-revision-it-found-nothing-of-3239.md)**:
the command may name the revision its sender decided on, and a confirmed order
at another is not ended.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
