# ADR-246 — Money taken in one step and not returned is kept unreturned, and the cancellation that follows declines nothing, amending ADR-049 and ADR-235

**Decision.** A `PaymentIntent` has a fifth status, `Unreturned`. When a
channel answers Start with `Captured` and the refund
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
makes at once is refused or only accepted, `ApplyStartResultCommand` moves
the pending intent to `Unreturned` with the provider's reference, raises
nothing, and commits; its result carries the fault's text, and
`AuthorisePaymentHandler` throws `PaymentMismatchException` with it once that
unit has committed. A rerun of that unit which finds the intent already
`Unreturned` hands the fault back the same way. `OpenPaymentCommand` finding
an `Unreturned` intent throws the same exception, so a duplicate delivery or
a replay from the error queue faults too and none starts the payment again;
for that status this replaces the acknowledgement
[ADR-049](ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md)
gives a resend that asks for the intent's amount and currency.
`OrderCancelled` finding an `Unreturned` intent records the cancellation and
does nothing else: no void, no `Refund` row and no `PaymentDeclined`. A
refund that fails for a `Captured` answer finding the intent already
`Cancelled` still faults and rolls back, as before, since that
cancellation's decline is already out. A notification for an `Unreturned`
intent changes nothing: a capture or a refund is recorded as `unapplied`,
and an authorisation or a decline as a `conflict`, logged as an error, in
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)'s
outcome names.
**Why.** Under
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
the fault rolled the unit back and left the intent `Pending` with no
reference, so when the saga's payment wait lapsed the cancellation found a
pending payment, called nobody, and published
`PaymentDeclined(order_cancelled)`. A decline says the order will not be
paid for, ADR-049's meaning for it, which is false while the money is taken
or its return only in flight; Notifications withholds the notice beside
that cancellation, but the verdict itself was the wrong record. The intent
has to say that the money is out before the fault is raised, and a unit
that throws commits nothing, so the state is committed by the second unit
and the fault is raised by the handler that dispatched it. An authorisation
is the wrong verdict too, so the intent raises none, and the payment
timeout `Compensating` receives ([§9.6](../09-messaging.md)) ends the wait as
it does for an authorisation abandoned on a cancelled order.
**Consequences.** Nothing in this repository moves an intent out of
`Unreturned`: the error queue's fault, which names the reference, and the
operator's payment read, which shows the status, are where a person learns
of the money, and returning it is theirs until the refund lifecycle settles
a refund by notification or by reconciliation. A replay from the error
queue faults again rather than asking the provider, so it is discarded once
the money is settled; before this decision a replay retried the refund under
its id. The order is still cancelled for `payment_timeout`
when the wait lapses, so the buyer reads the status that cancellation
gives, as before. The version before this one cannot read `Unreturned`, so
the release that carries it is made as ADR-235's was, with Payments'
consuming endpoints stopped until no replica of the version before is
left, and it is not rolled back while an intent holds the status. The
reference's channel never answers `Captured`, so none of this is reached on
it.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
the fault is thrown by `StartPaymentHandler`, which the bus's command and
`ReconcilePaymentCommand` both dispatch.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"Nothing in this repository moves an intent out of `Unreturned`" above no longer
holds. The one-step refund is a row, and where the provider only accepted it,
its settlement as succeeded records the intent as declined with
`DeclineReasons.OneStepUnsupported` and publishes `PaymentRefunded` and no
`PaymentDeclined`. "A capture or a refund is recorded as `unapplied`" no longer
holds of a refund event that names that refund. A refund the provider refused,
or failed later, still leaves the intent `Unreturned` and the money a person's,
now with a `refund_failed` review.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
no intent becomes `Unreturned` any more, since a start answered `captured` pays
for its order. What this record says of an intent that holds the status stands,
and so does the refund for one already cancelled. `ApplyStartResultCommand`
hands no fault back and `StartPaymentHandler` throws none; `OpenPaymentHandler`
still raises it for an intent that holds the status.

**Amended by
[ADR-417](ADR-417-a-cancelled-payment-found-taken-is-refunded-as-a-late-one-though-its-reference-was-never-recorded-3189.md)**:
a cancelled payment that the read by key finds taken in one step is refunded as a late one, and faults no unit. The
refund this record keeps is that of a Start answered `captured`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
