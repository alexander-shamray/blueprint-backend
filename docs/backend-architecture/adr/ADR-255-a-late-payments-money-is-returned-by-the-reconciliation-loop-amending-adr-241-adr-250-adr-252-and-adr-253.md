# ADR-255 — A late payment's money is returned by the reconciliation loop, amending ADR-241, ADR-250, ADR-252 and ADR-253

**Decision.** Money a notification or a check reports for a `Cancelled`
intent is returned by the reconciliation loop
([ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)),
and by nothing else. A report of such money, by a notification
([ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md))
or by a check, no longer ends the intent's checks:
`PaymentIntent.ReportPaidAfterCancellation` owes one at once. The check
asks the provider what it holds, with no unit of work open
([ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)),
and `ReconcilePaymentHandler` undoes it:

| The provider holds | What is done |
|---|---|
| An authorisation | `Void`, under the key `VoidRequest` builds for a void after a cancellation |
| A capture | `Refund` of what was taken, less every refund the provider holds that has not failed, under `RefundRequest.LateRefundId` |
| Nothing any more: the payment reads voided or declined | Nothing; the return is recorded |

`RecordLateReturnCommand` then records what came of it under the order's
lock. Money that went back stamps `PaidAfterCancellationReturnedAt` and
ends the checks, and the loop counts `returned`. A refund the provider took
and has not settled is `returning`: the payment is asked about again at the
loop's pace, past `ReconciliationOptions.CancelledGrace` too, and the
refund is sent again under the same id only while the provider's read does
not show it. A refund the provider declines, or took
and then reports failed, or holds beside money still not back, is
`unreturned`: the checks end, an error is
logged, and the money is a person's. A void or a refund that faults is a
check that faulted, and is asked again.

The notification ingress still calls no provider. `GET
/v1/payments/{orderId}` shows when money was reported after the
cancellation and when its return was recorded.

No event says the money went back, and no `Refund` row is written: the
review `PaymentReportedAfterCancellation` raises is still raised, and a
person closes it against that read.

**Why.** ADR-241 reports a late payment to a person and leaves the money
with the provider until that person acts, which for an authorisation is a
hold on a card for an order nobody will fulfil. The provider's own
operations undo it, and each is safe to send again under its key.

The loop does it, and not the unit that learns of it, because that unit
holds the order's lock and, for a notification, a provider's request: a
call to the provider there would make the ingress wait on the peer it is
answering. The loop already asks with no unit open, backs a faulting
channel off and takes a row again when a pod dies mid-pass.

The void has a key of its own because the cancellation spent the order's
void key on this same reference, and a provider replays its first answer
for a key: under that key the second void would release nothing. It is a
new key for a new act, not a key built another way, so
`docs/protocols/README.md`'s rule for a changed key does not apply.

The refund is of what the provider says it took, less what it says went
back or is on its way, so money a person returned at the provider's console
before the check is not returned twice.

**Consequences.** Switching `payments-reconciliation` off
([ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md))
now also stops a late payment's money going back, for as long as it is
off. ADR-252's row for the worker gains that, and its bound stands: a
payment found late keeps its check however long the loop was off.

A person reading a `payment_after_cancellation` review usually finds the
money already returned, and the review is still theirs to close. The
customer is told nothing by this service: `PaymentRefunded` is not
published for the return, since a refund has no identity of its own until
refund commands exist.

A capture of an authorisation the cancellation voided
([ADR-245](ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md))
is still only reported. Its intent is `Authorised`, which the loop does not
claim, so that money stays a person's.

`unreturned` is an error line and a count, with no alert. Alerts on the
loop's outcomes and their runbooks are still owed.

The migration adds a column and schedules nothing. A payment reported late
before this release owes no check and stays with its review, as does one
an old pod reports during a rollout, since that pod ends the check. One a
new pod reports and an old pod's pass then checks ends there too, with
nothing logged.

A person who refunds at the provider between the check's read and its
refund makes the provider decline the second, and the payment is counted
`unreturned` though the money is back.

The simulator keeps no state: a payment it reads as authorised or captured
reads so after its void or refund. A void or a refund that succeeds ends
the checks, so nothing asks again. The scripted refund it only accepts
never settles, so that payment is asked about, and its refund sent under
the same id, at the loop's ceiling for as long as the stack runs.

A last check past the grace that finds no payment under the reference ends
the checks of a late payment with no return recorded, as it ends any
other's.

**Amended by
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)**:
`unreturned` raises an alert of its own kind, and the alerts on the loop's
outcomes and their runbooks are done. "With no alert" and "still owed"
above no longer hold.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"No event says the money went back, and no `Refund` row is written" and
"`PaymentRefunded` is not published for the return" above no longer hold of a
refund. A late payment's refund is a row under `RefundRequest.LateRefundId`; it
publishes `PaymentRefunded` when it succeeds and `PaymentRefundFailed` when it
fails, which raises a `refund_failed` review beside the
`payment_after_cancellation` one. A void still writes no row and publishes
nothing. "The scripted refund it only accepts never settles" no longer holds
once the simulator's console reports its verdict.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
an `unreturned` payment keeps its check, so "the checks end" above no longer
holds of one. A payment "counted `unreturned` though the money is back" is so
counted once, since the next check finds the money back and records the return.
A refund that failed is not sent again by the checks that follow.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: money
for a payment attempt ended for a new price goes back the same way, with the reason `repriced`, and publishes no
`PaymentReportedAfterCancellation`.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
the money of a payment whose reference was never recorded is also found, under its start key or by the reference that a
repeated Start answers, and is returned the same way.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
