# ADR-253 — A provider may be asked what it holds under a start key, amending ADR-234, ADR-235, ADR-241, ADR-245, ADR-246 and ADR-252

**Decision.** Version 2 of the payment protocol gains one optional
operation, `findPayment`: `GET /v2/starts/{key}` answers the payment a
Start opened under that `Idempotency-Key`, or `404` where the channel holds
none. A channel offers it by stating `readByKey` in its capabilities. The
member is optional, and one left out is read as not offered; the four
capabilities
[`payment-provider-v2.yaml`](../../protocols/payment-provider-v2.yaml)
requires stay required. The port
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
describes, `IPaymentProvider`, gains `FindAsync`, and
`ProviderCapabilities` gains `ReadByKey`. The simulator states the
capability and holds nothing under a key but the two endings its README
scripts.

The work of an authorisation moves from `AuthorisePaymentHandler` to
`StartPaymentCommand`, which answers one of `StartOutcomes`. The bus's
command dispatches it and answers only whether it was refused, since the
consumer takes a command that answers a bare result;
`ReconcilePaymentCommand` dispatches it too, and the loop paces by the
outcome.
[ADR-246](ADR-246-money-taken-in-one-step-and-not-returned-is-kept-unreturned-and-the-cancellation-that-follows-declines-nothing.md)'s
fault for money not returned is thrown by `StartPaymentHandler`, and leaves
through whichever of the two dispatched it.

`OpenPaymentCommand` says when the Start it leaves is for a `Cancelled`
intent. For such a Start, and no other, `StartPaymentHandler` reads the
channel's capabilities and, where the read by key is offered, asks it
first:

| The channel | What is done |
|---|---|
| Does not offer the read | Start is issued again, as [ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md) has it |
| Holds nothing under the key | No Start is issued; the outcome is `NothingHeld` |
| Holds a payment | Start is issued again under the same key, and `ApplyStartResultCommand` undoes what it answers |
| Faults | The fault leaves the handler; no Start is issued in the read's place |

A `Pending` intent with no reference is started again with no read first,
whatever its channel offers.

A cancellation no longer ends the check of an intent with no reference, and
the loop's claim takes every `Pending` and every `Cancelled` intent whose
check is due. For one with no reference `ReconcilePaymentCommand`
dispatches `StartPaymentCommand`: `NothingHeld` is the outcome `unheld`,
asked again as a pending answer is, `Started` is `restarted`, and
`Acknowledged`, an intent that moved on since the claim, is `stale`. At the
last check of
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)'s
grace, `EndUnansweredChecksCommand` then takes the order's lock and ends
the checks of an intent still `Cancelled` with no reference, which is
`closed`.

**Why.** A redelivered `AuthorisePayment` for an order cancelled meanwhile
could not tell whether its first Start reached the provider, so it issued
Start again and voided the answer: for most such orders a payment was
opened at the provider only to be undone, and where the provider answers a
Start with a wait on the customer, the customer could be shown it. The loop
did not reach these intents at all, so a Start that did land, with no
redelivery behind it, left a payment nobody voided.

The read is by the start's key because that is the one name both sides
hold for a payment whose reference was never read. It is optional because
a provider that keeps no index by key cannot serve it, and a required
capability would be a new version (`docs/protocols/README.md`, *Changing a
version*). It has a route of its own, not a query on `/v2/payments`,
because the key is not the payment's identity there and a connector routes
by path. A version 3 was refused for an addition every deployed peer can
ignore, and asking in place of every Start was refused because a `Pending`
intent wants the payment opened, which only Start does.

The payment the read answers is not compared with the intent. It says only
that there is one; the Start replayed under the same key names it, and the
provider's own idempotency is what holds that replay to the first
request's body.

The check stays owed until the grace ends because a read that finds
nothing may be ahead of a Start still in flight at the provider.

**Consequences.** Every channel is asked for its capabilities, uncached,
before a Start for a `Cancelled` intent: a channel that offers the read
takes two calls for a check that finds nothing, and one that does not
takes the capabilities call before the Start it was already sent. A
capabilities read that faults leaves no Start issued, where before this
record the Start went out.

A channel that does not offer the read is otherwise started again as
before on the bus, and is now also started again by the loop, once for
each check until a reference is recorded or the grace ends.

The bus now relies on the loop: a redelivery that reads nothing while its
first Start is still in flight opens nothing and is done, and only a later
check finds the payment. With `payments-reconciliation` switched off, or
past the grace, that payment is not undone; ADR-252's "behaves as it did
before this record" no longer holds for it.

A notification for a `Cancelled` intent with no reference still answers
`409`
([ADR-245](ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md))
until a check or a redelivery records the reference.

The simulator keeps no state, so it holds nothing under a key a Start
really reached it with, only under the scripted endings. A cancelled
payment in the local stack whose void failed is therefore not started
again unless its order's identifier ends so; a connector in front of a
real provider must answer from what it holds.

No migration: an intent cancelled with no reference before this release
owes no check and gains none, and one an old pod cancels during a rollout
ends its check as before. An old pod's claim passes over what a new pod
left owing. The exception is an intent a pod older than ADR-252 cancelled
after a newer one opened it: that pod could not end the check, the claim
passed the row over, and it is now taken. Past its grace, its first check
is its last, and on a channel that cannot be asked that check issues
Start once more for an order cancelled long before.

Money a replayed Start finds taken in one step and not returned is still
[ADR-246](ADR-246-money-taken-in-one-step-and-not-returned-is-kept-unreturned-and-the-cancellation-that-follows-declines-nothing.md)'s
fault for a person. The return of a late payment's money, alerts on the
loop's outcomes and their runbooks are still owed.

**Amended by
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)**,
under which the reconciliation loop returns a late payment's money for a
`Cancelled` intent; money captured after a void is still only reported. Of
what this record's last paragraph lists as owed that return is done; the
alerts and their runbooks are not.

**Amended by
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)**:
the alerts on the loop's outcomes and their runbooks are done, and "still
owed" above no longer holds for them.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
`StartPaymentHandler` throws no fault for money not returned. `OpenPaymentHandler`
raises it for an intent that is `Unreturned`, and `ApplyStartResultHandler` for a
payment already cancelled whose refund was not made at once.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: an
attempt ended for a new price is checked as a cancelled order's payment is, but once its end was said a channel that
does not offer the read is sent no further Start for it. A payment read as voided under the key once no Start is in
flight is recorded and not started again.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
a payment read as captured is not started again but refunded, its reference and its money taken from that read. So
neither the row "Holds a payment" nor "It says only that there is one" above holds of it. On a channel that does not
offer the read, a payment that Start answers as authorised or as waiting on its customer is read by its reference before
it is voided, and is refunded where that read finds it captured. `StartPaymentCommand` answers a `StartedPayment`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
