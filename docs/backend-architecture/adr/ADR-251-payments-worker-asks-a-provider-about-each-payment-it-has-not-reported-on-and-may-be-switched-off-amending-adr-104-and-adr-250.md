# ADR-251 — Payments' worker asks a provider about each payment it has not reported on, and may be switched off, amending ADR-104 and ADR-250

**Decision.** A `PaymentIntent` carries `NextCheckAt`: when its provider is
next asked about it, or null where no check is owed. Opening an intent owes
one. A verdict, a decline, `Unreturned` and a report of money paid after a
cancellation each end it; a cancellation ends it only where the intent has
no reference, since a payment the provider opened may still be paid.

`ReconciliationWorker`, a loop of Payments' worker host
([ADR-250](ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)),
claims the intents whose check is due under a lease, as Shipping's
fulfilment loop claims shipments
([ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)):
one statement selects and leases, a second replica's pass skips the rows,
and a lease that lapses is taken again. The lease and the count of checks
are columns of `payments.PaymentIntents` and no part of the aggregate. An
intent younger than `ReconciliationOptions.PendingAge` is left to its
notification.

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
or holds another reference, is left alone. It writes no row of the
notification log: the provider named no event, and the intent's status is
what makes a second answer change nothing.

A check that settles nothing is asked again after
`ReconciliationOptions.Interval`, doubled at each check up to
`ReconciliationOptions.MaxInterval`; one whose answer a person must look at
(other money, a status the protocol does not name, money taken in one step)
waits the ceiling at once and is logged as an error. A cancelled payment is
checked until `ReconciliationOptions.CancelledGrace` after it was opened,
and one its provider has ended is checked no more. The loop is counted on
the `Payments.Reconciliation` meter by channel and outcome.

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
after it conflicts once and is repeated by its caller.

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

Intents opened by a release before this one owe no check until the
migration's backfill gives each pending one a check; one opened by an old
pod during a rollout owes none and ends as it did before.

Money the provider holds for a cancelled payment is still only reported,
by `PaymentReportedAfterCancellation`. Its return, alerts on the loop's
outcomes and the runbooks for them are owed by a later change, as is a
`Cancelled` intent with no reference, which nothing asks about.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
