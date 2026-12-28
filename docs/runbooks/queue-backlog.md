# Runbook — queue backlog

| | |
|---|---|
| Alert | `QueueBacklogGrowing`, `DeliveryLagHigh` and `QueueWithoutConsumer`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | A working queue above 1000 messages and rising over 10 minutes; or a service's event delivery p95 past [§13.7](../backend-architecture/13-observability.md)'s target over 10 minutes; or a working queue with no consumer for 5 minutes, which no operator switched off |
| Signal | `rabbitmq_queue_messages` and `rabbitmq_queue_consumers` from the broker's exporter; `messaging.delivery.lag` from the consumer; `messaging.endpoint.switched_off` from a switchable host, and `kube_deployment_spec_replicas` from kube-state-metrics, for what an operator switched off |
| Owner | The service team of the consumer ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Messages are arriving at a receive endpoint faster than its consumer takes
them, or nothing is there to take them. **Nothing has been lost**: every
message is still on the broker and will be delivered, so this is work running
late. That is why it is a ticket and not a page — a business process that has actually stopped
raises [`error-queue.md`](error-queue.md) or
[`outbox-broker.md`](outbox-broker.md) instead, and if one of those is firing
too, work it first. The lag alert reads the same way with one exception: a
message whose handler fails on every attempt raises the lag and then goes to
`_error`, which is the error-queue alert's page and not this ticket.

What users see is staleness: a projection behind its source, an order whose
saga has not moved, a shipment whose despatch has not reached the buyer's
timeline yet.

**`QueueWithoutConsumer` is the queue nobody reads**, and its `queue` says
which: go straight to *The lookalike* below, because there is no rate to
compare. The other two read one condition from opposite ends, for integration
events. The backlog alert carries `queue`, which names one receive endpoint,
and so says whose consumer is behind. The lag alert carries `service_name`, and
fires when events reach that service's consumers late, whether or not they have
piled up yet: a consumer that is slow at a low rate shows there long before a
thousand messages wait for it. Only event consumers record the lag, so a
backlog on a command queue or on Ordering's saga endpoint has no counterpart on
the lag side, and a quiet lag alert says nothing about them.

```promql
sum by (queue) (rabbitmq_queue_messages{queue!~".+_(error|skipped)"})

histogram_quantile(
  0.95,
  sum by (service_name, le) (rate(messaging_delivery_lag_seconds_bucket[10m]))
)
```

## First, decide whether it is arrival or service

A backlog is a rate problem and has exactly two sides.

- **Arrival went up.** A campaign, a replay, a backfill, another service
  catching up after its own outage. The consumers are taking messages at
  their usual rate or faster, and there are simply more of them.
- **Service went down.** A consumer retrying inside its own endpoint, a
  database that has slowed, a third party the handler waits on, or simply too
  few replicas. The consumers are taking messages more slowly than usual.

Depth rises either way, so it cannot tell them apart. The rate at which the
owning service finishes messages can: compare it with the same hour yesterday
before concluding anything about the consumer. MassTransit counts every
consumer type, commands and events alike, and errors are subtracted because a
retried message is consumed again without draining anything. The errors
series does not exist until a service's first fault, so it is coalesced to a
zero per service; without that, `-` matches nothing and a healthy service
reads as no data:

```promql
sum by (service_name) (rate(messaging_masstransit_consume_ea_total[10m]))
-
(
  sum by (service_name) (rate(messaging_masstransit_consume_errors_ea_total[10m]))
  or
  0 * sum by (service_name) (rate(messaging_masstransit_consume_ea_total[10m]))
)
```

It is per service, not per queue, so read the service that owns the queue the
alert names; a service with two busy queues blends them. Ordering's saga
endpoint is counted by `messaging_masstransit_saga_ea_total` and
`messaging_masstransit_saga_errors_ea_total` instead, in the same form.

```bash
kubectl -n <ns> get deploy <workload> -o jsonpath='{.spec.replicas}{"\n"}'
```

The retries are in Grafana's Explore, on the Loki data source, over the last
fifteen minutes, with the workload's `service_name`; the hosts log through
OpenTelemetry alone ([§13.4](../backend-architecture/13-observability.md)), so
`kubectl logs` shows nothing.

```logql
{service_name="<service>"} |~ "(?i)retry"
```

**The lookalike is a consumer that is not running at all.** A scaled-to-zero
Deployment or a crash loop produces a queue that grows and never drains, and
adding replicas to it adds pods that fail the same way. `QueueWithoutConsumer`
fires on it at any depth. Check the endpoint has consumers before scaling a
workload that has none:

```promql
sum by (queue) (rabbitmq_queue_consumers{queue!~".+_(error|skipped)"})
```

At zero, read the owning workload's pods (`kubectl -n <ns> get pods`) and then
its log, by the Loki query above without the filter: a pod that is not running
is the fault to work, and one that is running has an endpoint that did not
connect, which its log names. A crash loop that holds a connection for part of
each minute can hide from the alert, so read the restarts too.

A planned absence looks the same in the query, and `QueueWithoutConsumer`
leaves it out: an endpoint named in the operator switch
([ADR-113](../backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)),
and `suspended: true` in the chart
([§15.3](../backend-architecture/15-cicd-deployment.md)), which only the
services [ADR-104](../backend-architecture/adr/ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)
names may take. The backlog alert may still open while either lasts, without
the bound being near. Read the ADR's bound for that service before anything
else; ending it is `suspended: false` and a deploy, never a `kubectl scale`. A
consumer that is running but was never registered for a message its endpoint receives is
a different fault again, and raises [`skipped-queue.md`](skipped-queue.md)
rather than this.

**The lag alert cannot see that consumer, so read the other two for it.**
A restarted process exports as a new series, and `rate` counts nothing for a
series' first sample, which is where the late deliveries it makes while it
drains its backlog are recorded. A consumer restarting in a loop therefore
leaves the p95 with no data while `QueueBacklogGrowing` fires, and a quiet
`DeliveryLagHigh` beside a growing queue is that, not health. A consumer that
stays up but is slow is one series and does raise the lag.

## Mitigation before diagnosis

In order of preference: scale the consuming workload out; pause the producer if
it is a backfill somebody started; and only then consider whether the handler
itself is the problem. Scaling out is safe for every consumer in this platform
— §9.5's inbox filter makes a repeated delivery a no-op and §9.4's dispatcher
claims rows under a lease, so two replicas of a consumer do not double anything.

**A worker's replica count is a chart value and not an autoscaler's.**
[§15.3](../backend-architecture/15-cicd-deployment.md) gives each worker's
chart `autoscaling.enabled: false`, so scaling one out is `replicaCount` in its
own `deploy/helm/<chart>/values.yaml` rather than a `kubectl scale` that the
next deploy undoes
([ADR-063](../backend-architecture/adr/ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md)).
Three things before raising it:

- **Read the processor's rate limit first.** Each replica claims its own batch
  every tick — `FulfilmentWorker.ClaimBatchSize` and
  `TrackingWorker.ClaimBatchSize` against the carrier,
  `SendWorker.ClaimBatchSize` against the relay — so replicas multiply the
  calls a carrier or a relay receives. The lease stops two replicas making one
  call twice; it does nothing for a limit. A count past the limit turns a slow
  processor into a throttled one.
- **Rule the dependency out.** A worker held to its timeout by a slow carrier,
  relay, SMS provider, push provider or Keycloak shows the same overdue climb,
  and more replicas wait on it faster; the sections below say how to tell.
- **Not during a rollout.** §15.5's first rung scales the stable Deployment
  for its weight and, when it ends, restores the count it found on a rollback
  and the promoted release's declared count on a promotion, so a change made
  meanwhile is either undone or skews the canary's share. Ship the new
  count with the next deploy, or after the rollout finishes.

## What this does not cover

**It sees a receive endpoint and nothing past it.** A service whose work waits
in its own tables rather than on the broker is outside it. Shipping is that
shape: its consumers only write a row — a `Pending` shipment, or a
cancellation — and the carrier and address calls that make up the real work
are done by the fulfilment and tracking workers, so Shipping's queue stays
shallow however far behind those workers fall.

Their signals are `shipping.shipments.waiting`, the gauge of shipments past
their first failed pass by state, `shipping.carrier.unavailable` beside it,
and `shipping.shipments.overdue`, how long the longest-due row each pass would
claim has waited for one, by `pass`. Two more have alerts of their own:
`shipping.address.refused`, which [`address-refused.md`](address-refused.md)
works, and `shipping.shipments.unscanned`, the bookings the carrier has never
scanned, which [`unscanned-shipment.md`](unscanned-shipment.md) works and which
alone sees an events route that has gone, because a poll reads its 404 as
nothing yet and the other four stay flat. Before concluding from a quiet queue
that Shipping is healthy, read all five.

**The overdue gauge is the one that sees a row no pass has reached yet**, which
the waiting gauge and the unavailable counter cannot. Healthy, each claim takes
a due row within a tick of its worker's loop, so the age stays near zero. One
that climbs and keeps climbing is a pass that cannot keep up with its
population. On `tracking`, a carrier
slow enough to hold every pass to its request timeout does the same, so read
`shipping.carrier.unavailable` and the carrier's latency before scaling. With
the carrier healthy, the answer is `replicaCount`, as the paragraph on a
worker's replica count above says.

**Notifications is the same shape, and its lag ends even earlier.** Its event
consumers write a `Pending` row in `NotificationLog` for each channel the
deployment sends on — and, for an Ordering event that names its customer, the
order record — and acknowledge. Everything that leaves the service is a
worker's: the contact read, the mail and the SMS are the send worker's, which
also fans a push notice out into one `PushDeliveries` row per device, and each
push is the push send worker's. So `messaging.delivery.lag` for
`Notifications.Worker` stops when a consumer starts and never sees a wait on
Keycloak, the relay, the SMS provider or a push provider, and
`notifications-events` stays shallow while every notification waits behind a
relay that is down: its breaker parks the queue of rows rather than the
messages, so nothing piles up on the broker and nothing reaches `_error`. The
relay's breaker parks mail notices alone, the SMS provider's parks SMS notices
alone, and a push provider's parks its own platform's deliveries alone.

Its signal is `notifications.waiting`, the gauge of `Pending` notices and
deliveries past their first backoff, by the `step` they wait on. Read the step
before anything else:

- **`order_record`** — the event reached Notifications before its order's
  `OrderPlaced`, which §9.4 does not order, or a decline is waiting for the
  cancellation ADR-049 makes it read. Look upstream first: Ordering's outbox,
  and whether the Ordering events are arriving on `notifications-events` at
  all.
- **`contact`** — Keycloak is unreachable or is refusing this host's grant.
  `notifications.contact.refused` rising says it is refusing, which is a
  credential to fix, not an outage to wait out, and
  [`contact-refused.md`](contact-refused.md)'s alert pages on it. With
  Keycloak healthy, the step also counts a row this version cannot render:
  the worker's error line "stores parameters this version cannot read" names
  it, and it waits for a replica that can read it or for
  `DeliveryOptions.GiveUpAge`. It also counts an SMS notice whose deployment
  has stopped naming a provider, which waits the same way for one.
- **`relay`** — the relay is down or refusing. `notifications.mail.unavailable`
  by `cause` tells an outage (`transient`, `unconfirmed`) from somebody's
  decision (`tls`, `credential`, `rejected`), which backs off and waits for a
  fix rather than clearing on its own.
- **`sms`** — an SMS notice waiting on the SMS provider, which is down or
  refusing. `notifications.sms.unavailable` by `provider` and `cause` reads
  as the relay's counter does: `transient` is an outage, `credential` is
  `Sms__ApiKey` to fix, or `Sms__Fallback__ApiKey` where `provider` is
  `fallback`, and `rejected` is an answer the protocol does not define, from
  a wrong address or a connector that breaks it. A text waits on the provider
  it is with: an outage of the first is never handed to the second
  ([ADR-296](../backend-architecture/adr/ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)).
- **`devices`** — a push notice past its order record that has not fanned
  out: its device rows or, for the language, the contact read. With Keycloak
  healthy this is the database, and the worker's "failed; the row backs off"
  lines name the rows.
- **`fcm`** or **`apns`** — a delivery waiting on that platform's provider.
  `notifications.push.unavailable` by `provider` and `cause` reads as the
  relay's counter does: `credential` is a signing key to fix, as
  [`docs/secrets.md`](../secrets.md) says, and `rejected` a payload or an
  app id the provider will not take. A rejection waits a few attempts only: the
  delivery ends `rejected` at `PushSendWorker.MaxRejectedAttempts`, is not sent
  again once the payload is fixed, and never opens the breaker, so read the
  counter and not the park
  ([ADR-388](../backend-architecture/adr/ADR-388-a-malformed-push-token-is-its-own-fault-and-a-rejected-message-is-not-the-providers-2998.md)).
  `target_credential` ends its delivery the same way. It is FCM lacking a
  usable APNs or web push key for an iOS or web registration, which is added
  in the Firebase project and not in this deployment.
  A provider that answers and refuses is not a wait at all:
  `notifications.push.refused` by `reason` counts the deliveries ended
  `unregistered`, `malformed_token` or `invalid_token`. A
  `malformed_token` is text the app registered that is no FCM token, and its
  device row is deleted, so a burst of it is a client's defect; a burst of
  `invalid_token` across one platform is a deployment sending to the wrong
  sender or environment rather than devices going away. An APNs row whose
  token is `.` or `..` is counted `invalid_token` too, refused by the adapter
  without a call
  ([ADR-212](../backend-architecture/adr/ADR-212-a-value-spliced-into-an-outbound-path-segment-is-never-a-dot-segment-2165-amending-adr-084-and-adr-117.md)),
  and only a row registered before that record holds one, so it is a steady
  trickle from a few devices, never a burst. With the provider
  healthy, the step also counts a delivery this version cannot render: the
  worker's line "renders parameters this version cannot read" names it.

```promql
max by (step) (notifications_waiting)

sum by (cause) (increase(notifications_mail_unavailable_total[30m]))

sum by (provider, cause) (increase(notifications_sms_unavailable_total[30m]))

sum by (provider, cause) (increase(notifications_push_unavailable_total[30m]))

sum by (provider, reason) (rate(notifications_push_refused_total[10m]))

sum(increase(notifications_contact_refused_total[30m]))
```

`max` and not `sum`, because every replica reads the same table and reports
the same rows. The four counters of a row that backs off take
[`contact-refused.md`](contact-refused.md)'s window, the alert's, which
outlasts the backoff ladder's longest step; a shorter window reads zero
between a capped row's retries. A push refusal ends its delivery, so its rate
keeps the shorter one. **Waiting has an end**: a row `Pending` past
`DeliveryOptions.GiveUpAge` becomes `Undeliverable: gave_up`, so a waiting set
that falls without the dependency recovering is notifications given up rather
than sent, and the rows' `Reason` says which. A price proposal's notice ends
sooner, as `Undeliverable: expired`, once the customer's answer is due
([ADR-419](../backend-architecture/adr/ADR-419-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)):
nobody can act on it by then, and the row by itself is no sign of a fault. A
delivery's age is its notice's, so a push is never later than its mail could
be. A rising `order_record` alone during an Ordering backlog is the one step
that clears itself when upstream does.

**The overdue gauge is the one that says three replicas are too few.**
`notifications.overdue` is how long rows due for a pass have gone unclaimed
past two send ticks, in `shipping.shipments.overdue`'s form, and it sees the
row no pass has reached yet, which the waiting gauge cannot: that one counts
only rows a pass has already backed off. It reads the notices, the push
deliveries and the due `Accepted` texts, the SMS status reads' population, at
once, so it climbs for any of the three workers
([ADR-294](../backend-architecture/adr/ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)).
Healthy, it stays near zero, a due text reading up to a receipt tick less than
the grace. One that climbs while the relay, Keycloak, the SMS provider and both
push providers answer promptly is the send worker, the push send worker or
`SmsReceiptWorker` not keeping up with its population, and the answer is
`replicaCount`, as the paragraph on a worker's replica count above says. One
that climbs with any of them slow is a dependency holding every pass to its
budget, so read those first: for Keycloak, the SMS provider, whose status read
answering slowly holds `SmsReceiptWorker`'s pass to its budget as a slow send
holds the send worker's, and the push providers, the `contact`, `sms`, `fcm`
and `apns` steps above and the worker's outbound HTTP request duration by
`server_address`.
`notifications.contact.refused`, `notifications.sms.unavailable` and
`notifications.push.unavailable` count a refusal or a fault and never a slow
answer, so a flat one clears neither Keycloak nor a provider. The relay is not
HTTP and no instrument times a submission: `notifications.mail.unavailable`
counts a fault and never a slow answer either, so a relay that answers slowly
inside `MailHop`'s budget shows in none of these, and is ruled out at the relay
before `replicaCount` is raised.

```promql
max(notifications_overdue_seconds)
```

**The lag alert is measured at consumer start, and a failure can raise it.**
`messaging.delivery.lag` is recorded at the top of `Consume`, before a handler
runs, so a message's own handling time is outside its lag. A slow handler
shows through the messages queued behind it, which start late. A failing one
shows too: the endpoint's in-memory retry re-enters `Consume` for every
attempt, and each attempt records the message again, measured from its
original `OccurredAt`. So before scaling out on the lag, read the service's
consume error rate — the series is absent until the service's first fault, so
no data here means none:

```promql
sum by (service_name) (rate(messaging_masstransit_consume_errors_ea_total[10m]))
```

A lag that rose with the errors is a fault to find, not a shortage of
consumers. Only a failure that is never retried leaves the lag quiet.

The lag also compares a timestamp made on another machine, so a clock skewed
between two hosts moves it without anything being late — check the
publisher's and the consumer's clocks before scaling anything on the lag
alone.

## Closing it

The backlog alert clears on its own once the depth drops below a thousand or
stops rising, the lag alert once the p95 is back inside its target, and
`QueueWithoutConsumer` once the queue has a consumer again, which is before
what waited has drained.
Before closing, check the backlog **drained** rather than the producer
stopping — a queue nobody publishes to has an excellent depth. The owning
service's finished-message rate from the step above tells the two apart,
because a drained queue is still being fed: if that has collapsed too, the
incident is upstream and is not over.
