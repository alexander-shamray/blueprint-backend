# ADR-252 — Payments' worker asks a provider about unreported payments, and may be switched off, amending ADR-104, ADR-235, ADR-241 and ADR-250

**Decision.** A `PaymentIntent` carries `NextCheckAt`: when its provider is
next asked about it, or null where no check is owed. Opening an intent owes
one. A verdict, a decline, `Unreturned` and a report of money paid after a
cancellation each end it; a cancellation ends it only where the intent has
no reference, since a payment the provider opened may still be paid.
That report is made once: the intent keeps when, in
`PaidAfterCancellationReportedAt`, and a second finding of the same money,
by a notification or a check, is a repeat.

`ReconciliationWorker`, a loop of Payments' worker host
([ADR-250](ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)),
claims the intents whose check is due, those `Pending` and those
`Cancelled` with a reference, under a lease, as Shipping's
fulfilment loop claims shipments
([ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)):
one statement selects and leases, a second replica's pass skips the rows,
and a lease that lapses is taken again. The lease and the count of checks
are columns of `payments.PaymentIntents` and no part of the aggregate. An
intent younger than `ReconciliationOptions.PendingAge` is left to its
notification. The host refuses at start a lease shorter than
`ReconciliationOptions.MinimumLeaseSeconds`, which a batch's calls could
outlast.

For each claimed intent the loop dispatches `ReconcilePaymentCommand`, which
opens no unit of work, as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
authorisation opens none:

| The intent | What is done |
|---|---|
| `Pending`, with a reference | The provider is asked by reference, with no unit open, and `ApplyProviderStatusCommand` applies the answer in one |
| `Pending`, with no reference | `AuthorisePaymentCommand` is dispatched, which issues Start again under the order's key and records its answer |
| `Cancelled`, with a reference | The provider is asked; money it holds is reported as a notification would report it |

`ApplyProviderStatusCommand` takes the order's lock first, reads the intent
again and applies the answer through `ProviderVerdict`, the rule a
notification's kind goes through
([ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
so the two read one report one way. An intent that owes no check by then,
or holds another reference, is left alone, and one in any other status
owes none from then on. It writes no row of the notification log: the
provider named no event, and the check the intent no longer owes is what
makes a second answer change nothing.

A check that settles nothing is asked again after
`ReconciliationOptions.Interval`, doubled at each check up to
`ReconciliationOptions.MaxInterval`; one whose answer a person must look at
(other money, a status the protocol does not name, money taken in one step)
waits the ceiling at once and is logged as an error, as is money a Start
issued again finds taken and not returned
([ADR-246](ADR-246-money-taken-in-one-step-and-not-returned-is-kept-unreturned-and-the-cancellation-that-follows-declines-nothing.md)).
A cancelled payment is checked until `ReconciliationOptions.CancelledGrace`
after it was opened: the first check past it is the last, and ends the
checks whatever it could not apply, unless it finds money. A check that
faults is not an answer and is asked again. One its provider has ended is
checked no more. A pass starts on its tick and never before, however full
the last. The loop is counted on the `Payments.Reconciliation` meter by
channel and outcome.

**The worker's composition.** This amends ADR-250, under which the worker
held no handler, no channels and no switch. It now keeps every command and
query handler and drops only what a bus would call, registers the channels
as the API does, without the check for a channel an open payment names and
the host dropped, which one host is enough for, and reads
[ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)'s
switch file, whose check joins its readiness
([ADR-115](ADR-115-an-operator-switched-name-is-reported-by-an-operator-switches-readiness-check-1013.md)).
It still has no bus: a verdict the loop settles is staged in the outbox and
dispatched by the API at its tick. The `payments-worker` chart gains the
provider's address, the API's Secret for its key and the provider's egress,
and the library chart admits the capability on Payments' two charts.

**The worker may be switched off.** This amends
[ADR-104](ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md),
whose table classes services and gave Payments no switch. A chart's row
here is read with that table's, and the API's row stands:

| Service | May be off | Bound | Degraded while off |
|---|---|---|---|
| Payments-worker | Yes | `ReconciliationOptions.CancelledGrace` | A payment whose notification was lost is not found, so its order ends at `PaymentTimeout` as before this record, and the notification log is not purged |

An operator switches `payments-reconciliation` or `payments-retention` off
by name, or suspends the release. `PaymentsRetentionService` now starts its
next pass at once when one ended on its bound, and logs a warning.

**Why.** A notification is one delivery over a network the provider does
not control, and ADR-241 answers a failure with `503` in the hope of a
resend. A payment whose notification never arrives stayed pending until the
saga cancelled its order, with the customer's money held. Asking is the
other half of the protocol: `Get` reads what the provider holds, and Start
is safe to issue again under its key (ADR-235).

The claim is on the intent's row because the intent is what is asked about
and its status is what ends the asking: a table of its own would be a
second place to forget a payment in. The price is that a claim moves the
row's version, so a write that read the row before the claim and commits
after it conflicts once and is repeated: by the bus for a consumer, by the
provider's resend for a notification.

The answer is applied by the rule a notification is applied by because
they are two reports of one fact, and a rule each would drift. No row is
logged because the log's key is the provider's event id and an answer has
none; inventing one would let an invented id collide with a real one.

The worker may be switched off because nothing an order waits on runs
there: with it off the service behaves as it did before this record. The
API still may not. The bound is the grace because a suspension longer than
it leaves a cancelled payment one check, its last, to be found by.

**Consequences.** A provider is asked about every payment older than
`PendingAge` that it has not reported on, at most
`ReconciliationOptions.ClaimBatchSize` a tick for each replica. A provider
that bills or limits reads is paced by those options, and a deployment
states them under `Payments:Reconciliation`.

A payment waiting on its customer is asked about through the whole of its
wait, at the ceiling after the first few checks.

The migration gives a check to each intent already pending and to each
cancelled within the default grace that holds a reference. An intent an
old pod opens during a rollout owes none and ends as it did before, and
one an old pod settles keeps a check the claim passes over by its status.

A notification that commits across a claim of its intent conflicts once
and answers `409`, and the provider's resend applies it.

Money paid after a cancellation is reported once whichever of a
notification and a check finds it first, and however often. ADR-250's
"reported as late a second time", for a resend after its row is purged, no
longer holds.

Money the provider holds for a cancelled payment is still only reported,
by `PaymentReportedAfterCancellation`. Its return, alerts on the loop's
outcomes and the runbooks for them are owed by a later change, as is a
`Cancelled` intent with no reference, which nothing asks about.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
a cancellation ends no check, the claim takes a `Cancelled` intent with
no reference too, and an intent with none has `StartPaymentCommand`
dispatched. "Which nothing asks about" above no longer holds. Nor does
the switch row's account of the worker off: a cancelled payment whose
Start landed after a read by key found nothing is then not undone.

**Amended by
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)**,
under which a report of money paid after a cancellation owes a check at
once and no longer ends them, and the loop voids or refunds what the
provider holds. "A report of money paid after a cancellation" among what
ends a check, "reported as a notification would report it" as all that is
done for a `Cancelled` intent with a reference, and "is still only
reported" above no longer hold. The worker's row gains a line: while it is
off, money paid after a cancellation is not returned. Alerts on the loop's
outcomes and their runbooks are still owed.

**Amended by
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)**:
the alerts on the loop's outcomes and the runbooks for them, which the
last consequence above lists as owed, are done.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**,
under which the loop also claims a `Captured` or an `Unreturned` intent that has
an accepted refund, and settles each refund the provider's read shows settled.
"Those `Pending` and those `Cancelled` with a reference" as all the loop claims,
`Unreturned` among what ends a check, and "one in any other status owes none
from then on" above no longer hold where such an intent has an accepted refund.
The table gains a row: a `Captured` or `Unreturned` intent with an accepted
refund is asked about by reference, and `ApplyProviderStatusCommand` settles its
refunds.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
money taken in one step is no longer among the answers a person must look at. A
read of a `Pending` payment as captured settles it, for its own amount less what
the provider shows returned.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: an
order may wait on this worker. "Nothing an order waits on runs there" above no longer holds of an attempt ended for a
new price while its Start was unanswered: where that Start's own answer was lost, and no redelivery of its
`AuthorisePayment` says that it ended, a check does. The worker's row gains a line: while it is off, such an end may
never be said, and its order is then not attempted again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
