# ADR-413 — An order's unpaid payment may be ended and attempted again at a new amount, amending ADR-235, ADR-241, ADR-252, ADR-253, ADR-255 and ADR-372

**Decision.** An order's first payment may be attempted more than once, one attempt at a time and each for an amount of
its own. `EndPaymentAttempt` ends an unpaid attempt, `PaymentAttemptEnded` answers that it has ended, `OrderRepriced`
brings the amounts of the next, and `AuthorisePayment` names the attempt it asks for.

*Ended* is a promise: nothing of the attempt is held, and money found for it later goes back.

1. **The number.** An attempt is an intent of its own, numbered below zero in `PaymentIntent.Sequence`: attempt 1 is
   0, attempt 2 is -1, attempt *n* is 1 - *n*. Supplements keep the numbers above zero. No contract carries a number
   below zero. `AuthorisePayment` and `PaymentActionRequired` carry an optional `Attempt`, absent for attempt 1, and
   `EndPaymentAttempt`, `PaymentAttemptEnded` and `OrderRepriced` a required one. From attempt 2 a provider is asked
   under `{order}-a{attempt}`, which a payment due on delivery also takes as its reference. Attempt 1 keeps every key
   and refund id it had.
2. **An attempt that was paid is not ended.** No message says so. The attempt publishes `PaymentAuthorised`, or did
   already, and the sender takes that as its answer, as it takes `PaymentDeclined` for one that was declined. An attempt
   of a cancelled order is the cancellation's to end.
3. **What an ended attempt is.** Its intent is `Cancelled` with `DeclineReasons.Repriced`. It publishes no
   `PaymentDeclined`, which would cancel the order. Money reported for it raises no `PaymentReportedAfterCancellation`:
   the order goes on, and the review would tell a person otherwise. The reconciliation loop returns that money as
   [ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)
   has it, with the reason `repriced`.
4. **An end may have to wait** for an order Payments has not heard of, or for the amount of a later attempt. It is
   redelivered, as an authorisation is. The end of a later attempt that was never opened waits also until the attempt
   before it was said to have ended. It is then recorded and said at once, as attempt 1's is, so an `AuthorisePayment`
   that comes after it opens nothing.
5. **The next attempt waits** until the one before it was said to have ended and its own amount has arrived.
   `AuthorisePayment` is redelivered until then, so one attempt is live whatever a sender does.

An attempt with a provider's reference is ended once its provider was asked, between units of work and with none open
([ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)).
An attempt found paid is kept. One the provider reads as `voided` is ended with no second void. An unpaid one is voided,
and the end is said in the unit that voided it. A capture of another amount than the attempt's faults, because a void
returns no money taken, and a person decides.

An attempt with no reference is one whose Start is unanswered. Its end is recorded and not yet said. It is said by
whichever comes first: Start's own answer, once whatever it opened is undone, or a read by key that finds nothing held.
Such a read counts only when begun `PaymentIntent.StartInFlight` after the end, which is one minute.

**The end is said once**, and `PaymentIntent.EndSaidAt` records when. After that, an attempt that was never opened is
checked no more, nor is one whose payment was undone or is read as voided. Any other stays checked until
`ReconciliationOptions.CancelledGrace`
([ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md))
after its opening, one with no reference as
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)
has it. Money that lands in between is undone and raises no second event. Once the end was said, a channel with no read
by key is sent no further Start for the attempt.

Wherever a caller names the first payment, it is the live attempt: a capture, a refund, a cancellation and the action
read. The action read refuses a `sequence` below zero with a `400`. The operator's read answers the live attempt as its
`Intent` and the others in `EarlierAttempts`, and each payment and refund there carries its `Attempt`.
**Why.** An order may be priced again before it is paid, and a payment opened for the old amount cannot take the new
one: a provider answers a repeated key with the first request's payment. A second payment opened beside the first could
hold the customer's money twice. So the first has to be known to hold nothing, and `Pending` does not say that. It says
only that no news came, which is why the provider is asked before anything is voided.

A third key column, the attempt beside the sequence, was rejected. It rekeys `PaymentIntents` and `Refunds`, and a
replica of the release before, which finds a first payment by its order and sequence zero, would find two. Numbers below
zero leave every row and every query as they were until an attempt 2 exists. A message for *already paid* was rejected
because `PaymentAuthorised` says it.

The wait is as long as it is because a Start begun before the end is over well within it
(`ProviderHop.TotalRequestTimeout`), and none begins after the end but to be undone. A read made sooner could miss a
Start in flight. The checks go on after the end is said because a stalled process or a slow provider can outlast any
such wait, and saying the end only after the grace would leave the customer waiting a day to pay.
**Consequences.** Nothing sends `EndPaymentAttempt` or publishes `OrderRepriced` yet. Ordering will, and it has to keep
to this:

- It sends `EndPaymentAttempt` only once every Payments pod, the worker's included, runs this release. A pod of the
  release before reads `AuthorisePayment` for attempt 2 as one for attempt 1, lets a late `OrderPlaced` overwrite the
  new amounts, and refuses to read an intent numbered below zero. For that last reason Payments is not rolled back past
  this release once an attempt 2 exists.
- It publishes `OrderRepriced` only after `PaymentAttemptEnded`. The record holds one attempt's amounts, and a
  cancellation ends the attempt the record names, so one published sooner hides a live attempt from it.
- It bounds its own wait for `PaymentAttemptEnded`. After a crash the end is said by the loop's next check, which may
  be `ReconciliationOptions.MaxInterval` away, and an attempt that faulted for a person is not answered at all.

Outside the promise, money stays at the provider where it lands after the attempt's last check and no notification can
name it, while the reconciliation loop is off, or on a channel that has stopped offering the read by key. The grace
counts from the attempt's opening, so one ended later than that has its last check as its end is said.

A void can be made at the provider and its commit lost. Where the reconciliation loop reads that payment before the
command is redelivered, `voided` is a decline to it: the order is cancelled and not re-priced, and no money is held.

The refund of an ended attempt's late capture publishes `PaymentRefunded` or `PaymentRefundFailed` as any refund does,
and neither names an attempt. The BFF, Notifications and Receipts take it for a refund of the order's own payment.

**Amends**
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md),
whose pending payment ended only with its order and as a decline,
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md) and
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md),
under which money after an end always raised a review,
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md),
on whose worker no order waited,
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md),
under which a channel with no read by key was started again at every check, and
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md),
whose `Sequence` numbered the first payment and its supplements alone.

**Amended by [ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
both refund events carry an optional `EndedAttempt`, and the BFF leaves the order as it was on such a refund. Receipts
does not take such a refund for one of the order's own payment, contrary to what is said above.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
an attempt with no reference whose payment was taken says its end once that money is back.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
