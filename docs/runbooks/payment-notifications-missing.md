# Runbook — a channel's notifications not arriving

| | |
|---|---|
| Alert | `PaymentNotificationsMissing`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | More checks came to `settled` on a channel in the alert's window than its floor, and more than the notifications the channel's ingress took |
| Signal | `payments.reconciliation` from `ReconciliationMetrics`, against `payments.notifications` from `NotificationMetrics` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Payments learns that a customer has paid in two ways: the provider calls its
notification ingress, or Payments' worker asks the provider about a payment
nobody has reported on
([ADR-252](../backend-architecture/adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)).
A check that comes to `settled` found a verdict at the provider that no
notification had delivered: each one is a notification that never arrived.
**The worker is now doing the ingress's work on this channel**, so every
customer who pays through it waits at least `ReconciliationOptions.PendingAge`
longer for their order to move, and longer still where the first check was
too early. A check that settled a refund the provider had only accepted is
counted `settled` too
([ADR-258](../backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)):
there the notification that never arrived is a `refund_succeeded` or a
`refund_failed`.

## What is *not* affected

- **The orders complete.** A settled check publishes the same verdict a
  notification would have. This is delay, not loss.
- **A verdict Start answers at once.** It needs neither route.
- **Other channels**, each counted on its own.

This is also the last line: **while this alert fires, the loop is the only
thing settling the channel's payments.** Switching `payments-reconciliation`
off, or a worker that stops, turns the delay into orders that end at their
payment timeout.

## Telling notifications that do not arrive from ones that are turned away

Both leave the loop to find the verdicts. One is the provider not calling,
or not reaching, the ingress; the other is the ingress answering no.

```promql
sum by (channel, outcome) (increase(payments_notifications_total[30m]))

sum by (channel) (increase(payments_reconciliation_total{outcome="settled"}[30m]))
```

| The channel's notification counts | What it is |
|---|---|
| Nothing at all, under any outcome | Nothing reaches the ingress: the provider is not sending, or the route to the host is closed |
| `refused` rising | They arrive and are turned away: [`payment-notifications-refused.md`](payment-notifications-refused.md), whose alert should be firing |
| `limited` rising | They arrive faster than `NotificationIngressOptions.PermitLimit` allows a channel, or one address is over `AddressPermitLimit` |
| `unknown_reference` rising | They arrive for payments Payments holds no reference for |
| Requests counted under the channel `unknown` | They arrive at a path that names no configured channel |

## Find the cause

- **Nothing arrives.** Ask the provider's console what it sent and what it
  was answered: a notification address that still names another environment
  is the usual answer after a deploy. Then the route in:
  `networkPolicy.ingressFrom` in `deploy/helm/payments/values.yaml` names
  who may call the ingress, and a connector or an ingress controller left
  out of it is refused before the host sees a request.
- **`limited`.** Read the window against the channel's real rate. A provider
  that delivers in bursts, or several channels' deliveries leaving one
  address, needs a larger `Payments:Notifications` window. The host reads it
  at start, and no chart renders it until a change adds it to `payments`'
  ([ADR-343](../backend-architecture/adr/ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md),
  [ADR-245](../backend-architecture/adr/ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md)).
- **`unknown_reference`.** One answer of `409` to an event that overtook
  its payment's record is ordinary and the resend applies it. A steady run
  is a provider reporting payments this deployment never opened: its
  notification address points here from somewhere else.
- **`unknown`.** The path's last segment must be a name under
  `Payments:Channels`. A renamed channel leaves the provider calling the
  old one.

The payments the loop has settled say how long this has gone on. Each is a
line of the worker's:

```logql
{service_name="Payments.Worker"} |~ "no notification had said so"
```

## Fix it

Correct what the table named: the provider's address, the peer, the window
or the channel's name. Nothing needs replaying. A notification the provider
gave up on is a verdict the loop has already applied or will, and one it
sends late for a payment already settled is recorded as a repeat.

## Closing it

The alert clears when the window holds fewer settled checks than its floor
or fewer than the notifications taken. **A quiet hour clears it without a
fix**: no payments means nothing to settle. Close when `taken` is counting
for the channel again during real traffic and `settled` has fallen back to
the occasional notification that was merely slow.
