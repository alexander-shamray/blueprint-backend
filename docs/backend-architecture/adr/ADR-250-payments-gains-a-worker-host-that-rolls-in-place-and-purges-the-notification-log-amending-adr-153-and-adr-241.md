# ADR-250 — Payments gains a worker host that rolls in place and purges the notification log, amending ADR-153 and ADR-241

**Decision.** Payments has a second host, `Payments.Worker`, for the loops
that pace themselves. The service's Application and Infrastructure layers
take a `PaymentsHost` and are composed two ways, as
[ADR-118](ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)
composes Notifications:

| | `PaymentsHost.Api` | `PaymentsHost.Worker` |
|---|---|---|
| Endpoints | The service's routes and the probes | The probes |
| The bus and its consumers | Yes | No |
| The outbox wake, dispatcher and gauges | Yes | No |
| `RetentionPurgeService` | Yes | No |
| Handlers | Every one | None |
| `PaymentsRetentionService` | No | Yes |
| The database, on the runtime login | Yes | Yes |

The worker has no bus. It consumes nothing, and a row a later loop of its
stages in the outbox is dispatched by the API's dispatcher at its tick,
since the commit wake of
[ADR-228](ADR-228-a-commit-that-stages-an-outbox-row-wakes-the-dispatcher-and-the-tick-is-its-fallback-adding-to-adr-163-and-adr-131.md)
reaches only the process that committed. It reads no operator switch:
[ADR-104](ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)
gives Payments none, and its loops derive from `SwitchedPollingWorker` with
no switch to read.

The worker is the `payments-worker` chart: no Service, no Ingress, no
broker, no autoscaler
([ADR-063](ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md),
which this record extends to the chart),
two replicas, and no migration Job. The `payments` chart keeps the hook and
the worker's descriptor states `migratedBy: payments-api`, so the two roll
at one revision, a third pair under
([ADR-122](ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md)).
It is fenced as
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)
fences every workload, with no ingress peer at all, and is a row of the
composite host's table
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).

**A workload with no signal rolls in place.** Nothing arrives at the
worker: it serves the probes, which the `http` templates exclude, and
registers no consumer. Its descriptor therefore declares no signal, argues
an `httpExemption` and a `consumeExemption`, and states `offLadder`. This
amends
[ADR-153](ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md),
under which `offLadder` meant a chart under `Recreate` and nothing else.
The canary gate now holds that a workload on the ladder declares at least
one signal, that one declaring none is off it, and that `offLadder` without
`Recreate` is argued only by a workload that declares none and whose chart
switches off both its Service and its broker account, the two places work
arrives. The rollout is
unchanged: it already rolls a release off the ladder in place and refuses
it a rung. `smoke.sh` classes such a chart `unjudged`: it keeps the default
rolling update and its disruption budget, and is asked for no canary.

**The notification log is purged by age.** This amends
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md),
under which the log was never purged. `PaymentsRetentionService`, the
worker's alone, deletes rows of `payments.PaymentNotifications` received
before `NotificationLogOptions.Retention`. A deployment states the window
under `Payments:NotificationLog`; the host refuses one shorter than
`NotificationLogOptions.MinimumRetention` at start. A pass runs at start
and then at `PaymentsRetentionService.Interval`, deletes in batches and
ends after a bounded number of them, so a backlog drains over several
passes. Two replicas' passes take different rows.

**Why.** The provider's verdict on a pending payment is owed a loop that
asks for it when no notification comes
([ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)),
and the API is autoscaled on CPU: a loop inside it would run once per
replica the autoscaler happened to hold, on a signal that says nothing
about a host that waits. ADR-063 already decided that for Shipping and
Notifications. A host of its own is scaled by a person and paced by its
options.

The bus stays with the API because the commands and events Payments
receives end in a provider call a customer is waiting on, which is the work
an autoscaler should follow. Moving them to a hand-scaled host would make
the payment path's capacity a number someone has to remember to change.

The worker is given no broker account because it has nothing to say on the
bus that cannot wait one dispatcher tick. A second dispatcher would be a
second account's worth of egress and a second set of gauges for a host
whose work is, by its nature, already late.

A rung judges a workload by a series it emits when work arrives. A host
nothing arrives at emits none, and `analyse()` reads an empty series as a
reason to roll back, so on the ladder every rollout of the worker would
fail. Taking it off the ladder says what is true: no canary can tell a good
revision of it from a bad one. Its loops tolerate the rolling update that
follows, since a pass deletes or claims its own rows and a pod of the new
revision beside one of the old repeats nothing.

The log is the dedupe record and an audit trail of what a channel said. It
grows by a row per notification for ever, and nothing reads a row once the
channel has stopped resending its event and the intent has moved. The
default of `NotificationLogOptions.Retention` is longer than any resend
and long enough to answer what a channel reported about a recent payment.

**Consequences.** A bad revision of the worker is promoted without a
canary. Its readiness, its logs and the alerts on what its loops are for
are what catch it, and those alerts are owed with the loop that asks the
provider.

A resend that arrives after its row is purged is not told from a first
delivery. It is applied by the status it finds, which for a verdict already
recorded changes nothing; an event for a `Cancelled` intent is reported as
late a second time.

The worker holds no handler, because every handler needs the channels and
only the API registers them. The loop that asks the provider brings the
channels, the handlers it dispatches and the provider's egress to this host
with it.

`RetentionPurgeService` stays in the API, where every replica runs it as
before. `docs/personal-data.md` gains the log's row: it holds no payer
and is personal only through its order, as a parcel's tracking events are,
and its window is now a fact the map owes.

Still owed: the loop that asks the provider about a pending payment and
issues Start again for an intent with no reference, the return of a late
payment's money, and an operator switch for that loop with its row in
ADR-104's table.

**Amended by
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)**,
under which the worker keeps every command and query handler, registers the
channels and reads the operator switch, and its chart gains the provider's
address, key and egress. The table's `Handlers` row for the worker, "it
reads no operator switch" and "the worker holds no handler" above no longer
hold. Nor do "then at `PaymentsRetentionService.Interval`" for a pass that
ended on its bound, after which the next starts at once, and "reported as
late a second time", since that report is made once. Of the work this
record lists as owed the loop and its switch are done.

**Amended by
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)**,
under which the reconciliation loop returns a late payment's money for a
`Cancelled` intent; money captured after a void is still only reported. Of the
work this record lists as owed that return is done.

**Amended by
[ADR-256](ADR-256-payments-notification-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-252-adr-253-and-adr-255.md)**:
the alerts on what the worker's reconciliation loop is for are done, and
"those alerts are owed" above no longer holds for them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
