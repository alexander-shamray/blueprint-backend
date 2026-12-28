# ADR-235 — A payment intent may be pending on its customer, and Start is called between two units of work, amending ADR-049 and ADR-218

**Decision.** A `PaymentIntent` has four statuses, `Pending`, `Authorised`,
`Declined` and `Cancelled`, and is opened `Pending` before the provider is
asked. `AuthorisePaymentCommand` carries `ISpansUnitsOfWork`, so
`TransactionBehavior` opens no unit for it and refuses it an idempotency
key; its handler dispatches two commands that each open their own.
`OpenPaymentCommand` takes the order's lock, checks the command against the
placed record and commits the pending intent. The handler then calls
`IPaymentProvider.StartAsync` with no transaction and no lock held.
`ApplyStartResultCommand` takes the lock again and records the answer by the
status it finds. An answer that needs the customer leaves the intent
`Pending` with the provider's reference and a `PaymentAction`, its kind,
value and expiry, and publishes no verdict. An intent with no recorded
answer is started again, so a redelivery of the command finishes what a
crash between the units left, under the same `start:{OrderId}` key.

`OrderCancelled` finding a pending intent cancels the payment at the
provider when it has a reference, moves the intent to `Cancelled` and
publishes `PaymentDeclined` with `DeclineReasons.OrderCancelled`, which is
the verdict the saga's compensation waits on. An answer that finds the
intent already cancelled is undone at the provider, a void for an
authorisation or an action and a refund for a capture, and its reference is
kept so a redelivery does not ask again; it publishes nothing. A decline has
no reference, so a redelivery asks again and the key answers as before.

The order's own customer reads the action at
`GET /v1/payments/{orderId}/action`, which answers only while the intent is
pending, the action unexpired and the caller the customer the order's
record names. Every other case is 404, another customer's order included,
and no answer may be cached. The value lets its bearer pay, so it is in no
log line, no exception's text, no printed record and not in the operator's
read, which shows the kind and the expiry.

**Why.** [ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
voided a payment that needed its customer, because the intent had nowhere
to wait. A provider that redirects, or shows a code to pay by, is the
ordinary case for the channels an adopter adds, so the wait has to be a
state. A wait of minutes cannot hold a transaction, and
[ADR-218](ADR-218-a-provider-call-inside-the-lock-is-bounded-against-the-connection-pool-2211-amending-adr-049.md)
bounded the call inside the lock only because it was inside. With the
intent committed first, the lock is held for two short units and the
provider's latency holds neither a connection nor the order's row.
[ADR-049](ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md)'s
ordering survives without the lock spanning the call: a cancellation is
serialised against each unit, so it either finds the pending intent and
ends it, or is found by the unit that records the answer.

**Consequences.** A cancellation no longer waits for an authorisation in
flight, and an authorisation that lands after it is voided without a
`Refund` row and without `PaymentRefunded`, since the customer was never
told money was held. `DeclineReasons.ActionUnsupported` is gone. A payment
that takes the money in one step keeps ADR-234's rule, refunded at once and
declined with `DeclineReasons.OneStepUnsupported`. The void a cancellation
makes, and the void or refund that undoes a late answer, are still made
inside a unit under the lock, so
[ADR-070](ADR-070-payments-calls-its-provider-inside-its-consumers.md)'s
grant and ADR-218's bound stand for them. A commit that fails after the
answer is recorded retries the second unit alone when the retry is in
process; a redelivery calls the provider again under the same key, which
the protocol answers as it did.

The version before this one cannot read `Pending` or `Cancelled`, and every
payment is `Pending` between its two units. So the release that carries this
is not a rolling one for Payments: it is made as
[`docs/protocols/README.md`](../../protocols/README.md) makes a release
that changes a key, with the consuming endpoints stopped until none of
their messages is in flight and no replica of the version before left to
consume, and it is not rolled back while an intent holds either status.

A cancelled intent with no reference cannot say whether the provider was
reached, so a redelivery starts it again to learn what to undo. Where the
first Start never arrived, that opens a payment for a cancelled order and
undoes it at once, which ADR-049's rule did not allow and this decision
accepts over leaving an authorisation nobody recorded. A one-step payment
whose refund the provider refuses or only accepts still faults for a
person, as ADR-234 has it, and leaves the intent pending with no reference;
a cancellation that follows then declines it with the money not yet
returned, so the fault, not the decline, is what says where the money is.

Nothing tells the customer a payment is waiting on them: no event is
published when the action is recorded, because no service consumes one
yet, and a client asks the action read. Nothing completes a pending
payment either, since the provider's verdict arrives by notification or by
reconciliation and neither is built; until they are, a payment that needs
its customer ends when the saga's payment wait lapses, which cancels the
order and so the payment. Money a customer pays after that cancellation is
not found by anything in this repository until reconciliation is.
`No_command_handler_dispatches_a_command` excepts the handler of a command
that carries the marker, and `ArchitectureTests` holds that such a handler
takes the dispatcher and the channels and nothing else, so its work is its
dispatches and the call between them. `TransactionBehavior` refuses a
marked command dispatched inside a unit already open.

**Amended by
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)**,
under which Payments' worker asks the provider about a pending payment no
notification settled and issues Start again for an intent with no
reference. "Neither is built" above no longer holds, and money paid after a
cancellation is found and reported; its return is still owed.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
a Start for a `Cancelled` intent is issued again only where the channel
cannot say what it holds under the key, or says it holds a payment. The
work is `StartPaymentCommand`'s, which `AuthorisePaymentCommand` dispatches.

**Amended by
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)**,
under which an intent gains the status `Captured`, reached from
`Authorised` on a capture. "A `PaymentIntent` has four statuses" above
counts neither it nor ADR-246's `Unreturned`, and the release that carries
it is made by this record's rule.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
an order may have several payments, each a `PaymentIntent` of its own, and the
action read answers for the one its `sequence` names. A supplement waits on its
customer and is started between two units as the first payment is.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
a start answered `captured` no longer keeps ADR-234's rule of a refund and a
decline. It is the verdict and the capture at once.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: an
order's first payment may be attempted again, each attempt an intent of its own. An unpaid one is ended as `Cancelled`
without the `PaymentDeclined` a cancellation publishes, and an answer to Start that finds it so ended says that it
ended.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
an answer of `authorised` or `action_required` that finds the intent cancelled is not always voided. A payment read as
captured, under its start key or by the reference in that answer, is recorded, reported and refunded by the
reconciliation loop, and one read so under its key is not started again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
