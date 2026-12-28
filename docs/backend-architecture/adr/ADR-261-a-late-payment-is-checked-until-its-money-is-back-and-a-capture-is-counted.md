# ADR-261 — A late payment is checked until its money is back, and a capture is counted, amending ADR-108, ADR-234, ADR-255, ADR-256, ADR-257, ADR-258 and ADR-260

**Decision.** A late payment whose money did not all go back keeps its check.
`RecordLateReturnHandler` still answers `unreturned` and logs the reason, and
ends the checks only when the money is back, so the loop asks again at
`ReconciliationOptions.MaxInterval`, past `ReconciliationOptions.CancelledGrace`
too, and counts `unreturned` each time. `ReconciliationOutcomes.IsForAPerson`
now names that outcome. A refund that has failed is never sent again:
`ApplyProviderStatusHandler` answers `return_refused` for a payment whose refund
under `RefundRequest.LateRefundId` is a `Failed` row, and the check then only
reads. `ReconcilePaymentHandler` asks whether the provider shows the money back
before it asks whether this service's own refund failed, so what a person
returned at the provider ends the checks as this service's own refund would.
Payments counts its captures in `payments.captures`, by the intent's channel and
by one of `CaptureOutcome`'s codes: `captured`, `declined` for any refusal of
the provider's, and `voided` for an authorisation the order's cancellation had
released. `CapturePaymentCommand` opens no unit of its own; it dispatches
`TakeCaptureCommand`, which holds the capture's whole unit and answers what it
came to, and counts that once the unit has committed. A trigger that changed
nothing is not counted. A seventh rule in `platform-payments`,
`PaymentNotCaptured`, is true for any `declined` or `voided` in its window and
is a ticket. [§13.6](../13-observability.md) owns its condition and
[§13.9](../13-observability.md) its runbook, which has a game-day script. The
BFF's projection moves an order's `asOf` on a `PaymentCaptured` only where the
event gives the payment its currency, which is where a response changes.
**Why.** The rule
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)
wrote for a payment that needs a person holds because such a payment is counted
again while it disagrees. `unreturned` was counted once and asked about no more,
as
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)
had it, so its alert cleared a window later with the customer's money still
held. A gauge over the table was rejected: with the checks over, nothing would
ever write that the money had gone back, and the alert could never clear. The
provider's read is the only record of a refund made at its console, so the check
that reads it is what has to go on. The refund is not repeated because its id
replays the refusal, and because the sum owed changes once a person has returned
a part, which makes the same id a key with other figures. A capture was an error
line and a review row, with no figure for how many are taken and no alert, which
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)
and
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)
list as owed. Orders awaiting review have no loaded rule, so a despatched order
whose money did not come told nobody. The counter is recorded after the commit
because [§13.3](../13-observability.md) wants it there: a capture whose commit
fails is made again under its key, and a count inside the unit would count it
twice. The intent's own transition is the claim, since it moves once. The marker
`ISpansUnitsOfWork` is what lets a handler act after a unit it dispatched
([§6.3](../06-cqrs.md)), and the bus still sends a command that answers a bare
result, as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
does. The provider's reason is not a label, because the protocol leaves it open.
A fault has no outcome here: past its redeliveries it is in an error queue,
which pages, and the time spent before that shows in
`payments.provider.unavailable`. A client told of a moved `asOf`
([ADR-108](ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md))
reads the order again, and after a capture found nothing changed.
**Consequences.** A late payment nobody returns is asked about for ever, at the
ceiling, and logs an error each time; that is the alert holding, and the
provider pays one read a payment for it. Money returned where the provider
cannot show it, such as a bank transfer, has no read that ends the checks, so
the runbook has the one statement that records it, and it publishes nothing. A
payment whose checks had ended before this release owes none and stays with its
review, as does one a pod of the release before finds `unreturned` during the
rollout. The loop switched off still silences the rule, as checks that fault do.
A last check past the grace still ends the checks where it finds no money: no
payment under the reference, one still pending, or a status the protocol does
not name. `PaymentNotCaptured` clears a window after the last failure, with the
order still unpaid: a capture is refused once and nothing asks again, so what
stays is the `capture_failed` review. A gauge over refused captures was rejected
for the late payment's reason: an order settled another way would hold it for
ever. A process that dies between the commit and the count loses that count, and
the redelivery finds the intent moved and counts nothing; the event is staged in
the unit, so it and the review it raises are not lost. A capture a notification
reports moves the intent without this command, so `payments.notifications`
counts it and `payments.captures` does not. A write that only keeps a fact no
response returns leaves `asOf` where it was, so it is no longer always the
instant of the row's last write; the capture's two columns are the one such
fact.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
an attempt ended for a new price whose end is not yet said keeps its check past the grace whatever that check finds.
The statement that records its money's return leaves it one check, which publishes `PaymentAttemptEnded`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
