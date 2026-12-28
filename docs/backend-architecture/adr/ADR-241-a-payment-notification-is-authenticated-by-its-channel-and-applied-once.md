# ADR-241 — A payment notification is authenticated by its channel and applied once

**Decision.** A channel reports what became of a payment at
`POST /v1/payments/notifications/{channel}` on Payments' own host. The
route is anonymous at the HTTP layer: it hands the raw body and the headers
to the channel's `IPaymentProvider.ReadNotification`
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)),
which alone knows the channel's signature scheme, and applies what it
returns. A name that is no configured channel, a channel with no secret, a
bad signature, a stale timestamp and a body that does not parse are all one
`401` with no reason. A channel accepts a signature under either of two
secrets, `NotificationSecret` and `NotificationSecretPrevious`, and tries
both whichever matches first.

`ApplyNotificationCommand` runs in one unit of work. It finds the order by
the channel and the reference, takes the order's lock, and only then asks
`IPaymentNotificationLog` whether the channel's event id is already held;
a repeat is answered as the first was and changes nothing. Otherwise it
applies the event by the status it finds and adds the log's row,
`payments.PaymentNotifications`, keyed by channel and event id, with one
of six outcomes:

| Outcome | When | What changes |
|---|---|---|
| `applied` | `authorised` or `declined` for a `Pending` intent | The intent moves and its verdict is published |
| `repeat` | The verdict the intent already records, or `declined` for a `Cancelled` one | Nothing |
| `unapplied` | `captured`, `refund_succeeded`, `refund_failed` | Nothing |
| `late` | `authorised` or `captured` for a `Cancelled` intent | `PaymentReportedAfterCancellation` is published |
| `mismatch` | `authorised` with another amount or currency than the intent's | Nothing; an error is logged |
| `conflict` | A verdict that contradicts the recorded one | Nothing; an error is logged |

A decline may carry a `reason`, held to
[ADR-084](ADR-084-a-third-partys-answer-is-held-to-a-character-set-before-it-is-recorded.md)'s
character set and `ProviderLimits.MaxReasonLength`; without one the intent
records `DeclineReasons.DeclinedByProvider`.

The route answers `204` for every event it took, whatever the outcome;
`409` for a signed event whose reference this host does not hold, which is
not logged; `413` for a body over `NotificationEndpoints.MaxBodyBytes`,
counted as it is read; and `429` past `NotificationRatePolicy`'s fixed
window, which is partitioned by the configured channel, every other name
sharing one partition. The route is `RetrySafe(Convergent)`
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)).
The gateway's `payments-admin` route matches `GET` alone, so the ingress is
not reachable from the public edge.

`PaymentReportedAfterCancellation` is an integration event. Ordering
consumes it on `ordering-commands` and raises a review with
`ReviewReasons.PaymentAfterCancellation`.

**Why.**
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
left a payment that needs its customer with nothing to complete it. A
provider's verdict on such a payment arrives when the customer has acted,
by a call the provider makes, and the caller of that call holds no token
this platform issued: its proof is a signature over the bytes it sent,
under a secret the channel shares. A policy on the route could not check
that, and a scheme checked in the route would put one provider's dialect in
the host, which ADR-234 keeps behind the port. Refusals read alike because
each difference is a fact about the deployment, which channels exist and
which have a secret, that an unauthenticated caller has no claim to.

A provider delivers at least once and may deliver two copies at the same
moment. The log check made before the lock lets both pass it; made after,
the second waits for the first's commit and finds its row. The same lock is
the one a cancellation and Start's answer take (ADR-235), so the three are
applied one after another and each sees what the last one left.
`NotificationRaceTests` runs both races on a real engine and fails with the
lock removed.

`409` and not `204` for an unknown reference, because Start's answer is
recorded in a unit of its own and an event can overtake it: a `204` would
tell the provider the event was delivered and it would never come again.
It is not logged, or the resend would be read as a repeat.

`204` for a mismatch or a conflict, because the event was received and a
resend changes nothing; what it needs is a person, and the error line and
the row are for them. The intent stays as it was, so a pending one still
ends by the saga's own wait.

The late payment is an event and not a send of `FlagOrderForReview`, which
is what the plan for this change intended, because the service's outbox
publishes and does not send, and a send from an HTTP request has no
consumer's scope to make it transactional with the row. The review is the
same; the cost is one more contract in `Common.Contracts.Payments.V1` and
one more consumer on Ordering's queue. The ingress makes no call to the
provider, so the money is not returned here.

Two secrets, because the provider signs and this host verifies: a rotation
is complete when the provider has changed, which no restart here observes,
so for a while both values must open the route (`docs/secrets.md`).

The limit is taken before the signature is read because reading it costs a
body and an HMAC, and it is per channel so one provider's burst is not
another's outage. Names that are no channel share one window, or a caller
could open a window for each name it can spell.

**Consequences.** The simulator still sends nothing, since a signed
callback is a program and WireMock's mappings are not one; a test is the
provider side through `NotificationSigner`, and in Compose a payment that
needs its customer still lapses unless a person posts the notification
`deploy/compose/psp-simulator/README.md` shows.

A caller that can reach the route without a secret can spend a channel's
window, and the provider's signed deliveries are then answered `429` until
it passes. The route is off the public edge and ADR-065's fence admits
only the workloads `networkPolicy.ingressFrom` names, the provider sends
again, and reconciliation, when it is built, does not depend on the route
at all; a budget for signed traffic that refused traffic cannot spend is
not built. Two things still tell such a caller a configured channel from
a made-up name: once the shared window is spent a made-up name answers
`429` where a configured one answers `401`, and a refusal for a made-up
name or a channel with no secret computes no signature and so answers
sooner.

`captured` and the two refund events are logged and applied to nothing,
because an intent has no captured status and a refund no identity of its
own yet. A provider that confirms a one-step payment by notification alone
is therefore not usable. Money reported for a `Cancelled` intent is flagged
for a person and not returned. An intent that was `Authorised` when its
order was cancelled is voided and stays `Authorised`, so a `captured`
reported for it afterwards is `unapplied` like any other and nobody is
told. The log is never purged; it holds no payer,
only the channel's ids, the money and the times, so `docs/personal-data.md`
has no row for it. A `Cancelled` intent with no reference cannot be found
by a notification at all, which answers `409` for as long as the provider
resends. `(Channel, Reference)` is indexed and not unique, and a reference
two intents share is treated as unknown.

Still owed, each by a later change: a worker that asks the provider about
a payment whose notification never came, returns a late payment's money
and purges the log; capture and the `Captured` status; refund commands and
the refund events' meaning; and a simulator that calls back, with the
conformance image that needs it.

**Amended by
[ADR-245](ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md)**:
a channel's window is spent by signed requests alone, behind a window by
sending address taken before the signature; an unknown name and a channel
with no secret compute a signature before refusing; a `captured` for an
`Authorised` intent whose order was cancelled is `late`; and a reference
matches only when equal in every character. This record is otherwise
unchanged.

**Amended by
[ADR-249](ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md)**:
the simulator calls back, through `tools/psp-simulator`, a console a person
or a test runs, and `NotificationSigner` lives there; the conformance image
is still owed. This record is otherwise unchanged.

**Amended by
[ADR-250](ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)**,
under which the log is purged by age, by a loop of Payments' worker host.
"The log is never purged" above no longer holds, and of the work this
record lists as owed the purge is done.

**Amended by
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)**,
under which a worker asks the provider about a payment whose notification
never came and applies the answer by this record's rule, writing no row of
the log. Of the work this record lists as owed that loop is done; the
return of a late payment's money is not.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
a `Cancelled` intent with no reference answers `409` only until a check
or a redelivery records its reference, not for as long as the provider
resends.

**Amended by
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)**,
under which the reconciliation loop voids or refunds money reported for a
`Cancelled` intent. This record's handler still calls no provider. Of the
work this record lists as owed the return of a late payment's money is
done; money captured after a void is still only reported. "Money reported
for a `Cancelled` intent is flagged for a person and not returned" above no
longer holds: it is flagged and returned.

**Amended by
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)**,
under which an intent has a `Captured` status. In the table above,
`captured` leaves the `unapplied` row for an `Authorised` intent whose order
is not cancelled: within the amount held it is `applied`, the intent moves
and `PaymentCaptured` is published; above it, it is a `mismatch`; and for a
`Captured` intent `captured` and `authorised` are each a `repeat`.
"`captured` and the two refund events are logged and applied to nothing,
because an intent has no captured status" above no longer holds of
`captured`. Of the work this record lists as owed, "capture and the
`Captured` status" is done; refund commands and the refund events' meaning
are still owed.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**,
under which a refund has an id. In the table above, `refund_succeeded` and
`refund_failed` leave the `unapplied` row where the event names a refund
Payments holds: one that settles an `Accepted` refund is `applied`, and
`PaymentRefunded` or `PaymentRefundFailed` is published; the verdict the refund
already records is a `repeat` and the other one a `conflict`; another amount or
currency than the refund's is a `mismatch`. An event that names no refund held
is still `unapplied`. "A refund no identity of its own yet" above no longer
holds, and of the work this record lists as owed, "refund commands and the
refund events' meaning" is done.

**Amended by
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)**:
of the work this record lists as owed, the conformance image is done.

**Amended by
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)**:
the table above has rows of its own for an intent that is `OnDelivery`, whose
money this ingress is the only way to record. A `declined` report for one leaves
the intent where it is, and a `captured` one for less than was due is applied.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
`captured` leaves the `unapplied` row for a `Pending` intent too: for the
intent's money it is `applied`, with the verdict and the capture published, and
for other money a `mismatch`. For a `Declined` intent it is a `conflict`. "A
provider that confirms a one-step payment by notification alone is therefore not
usable" above no longer holds.

**Amended by [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)**: money
reported for a payment attempt ended for a new price is `late` too, and publishes no `PaymentReportedAfterCancellation`,
since its order goes on.

**Note, 2026-12-29.** A `late` report is news of money nobody has dealt with, and not every report for a `Cancelled`
intent is. Where Start's answer, a hold or money, came after the order was cancelled, the unit that applied it voided
the hold or refunded the money at once, and the intent now records which. The provider's own delayed notification of
that hold or that money is then a `repeat` and raises no review, since nothing is left for a person to deal with. A
capture reported after a void stays `late`, as does any report of an attempt that Start answered by waiting for its
customer, of one its provider was only read about and showed voided, since that view does not say whether it was ever
held, and of an intent from before the record was kept (#3014).

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
