# Runbook — a channel's notifications refused

| | |
|---|---|
| Alert | `PaymentNotificationsRefused`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | More `refused` requests to a configured channel in the alert's window than its floor, and more than the channel's `taken` |
| Signal | `payments.notifications`, from `NotificationMetrics`, `src/Services/Payments/Payments.Api/Endpoints` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

A payment provider reports what became of a payment by calling Payments'
notification ingress, and proves it is the provider by signing the request
with the channel's secret
([ADR-241](../backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
The ingress is turning those requests away. **If they are the provider's
own, no verdict arrives by notification on this channel**: a customer who
has paid waits until the reconciliation loop asks the provider, which is
`ReconciliationOptions.PendingAge` after the payment was opened at the
soonest, and their order sits unconfirmed for that long.

A refusal never tells its caller why, and the host does not log why either:
the answer is `401`, or `413` for a body over
`NotificationEndpoints.MaxBodyBytes`.

## What is *not* affected

- **Payments are still settled.** The loop finds each verdict by asking
  ([ADR-252](../backend-architecture/adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)),
  so orders complete, late. With `payments-reconciliation` switched off as
  well, they do not: check that first. **Nor are they on a channel collected
  on delivery**, which the loop never asks
  ([ADR-270](../backend-architecture/adr/ADR-270-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)):
  a collection refused here is recorded only when its sender sends it again, so
  have them resend every one since the first refusal.
- **Other channels.** Each has its own secret and its own count.
- **A verdict Start answers at once.** It never comes by notification.
- **`limited` and `unknown_reference`.** A request over a window is answered
  `429` and one that overtook its payment's record `409`; the provider sends
  both again and neither is counted here.

## Telling the provider's refused deliveries from somebody else's

Both raise the same count. A request that is not the provider's is a
refusal doing its job, and the fix is at the network; the provider's own
being refused is the incident. Three reads separate them.

```promql
sum by (channel, outcome) (increase(payments_notifications_total[30m]))

sum by (channel) (increase(payments_reconciliation_total{outcome="settled"}[30m]))

sum by (http_response_status_code) (
  increase(http_server_request_duration_seconds_count{
    service_name="Payments.Api",
    http_route="/v1/payments/notifications/{channel}"}[30m]))
```

| What they show | What it is |
|---|---|
| `taken` has stopped, `refused` rose as it did, and `settled` is rising | The provider's own deliveries are refused: the secret or the clock |
| `taken` continues at its usual rate beside the refusals, and `settled` is flat | Somebody else is calling the ingress under this channel's name |
| The refusals are `413` | Bodies over the limit: a provider that changed what it sends, or a caller probing |

## Find the cause

- **The secret.** A notification is accepted under the channel's current
  secret or its previous one. Compare what the pods mount with what the
  provider signs with: `paymentProvider.notificationSecretRef` in
  `deploy/helm/payments/values.yaml`, or the channel's own entry under
  `paymentProvider.channels`. A rotation that changed the provider before
  the pods held the new value refuses everything until they do, and a
  channel with no secret stated refuses every request by design.
- **The clock.** The signature covers a timestamp, and one further than
  `NotificationSignature.Window` from the host's clock is refused whatever
  signed it. Compare the pod's time with the provider's.
- **The caller.** `networkPolicy.ingressFrom` in the same values file names
  the workloads that may reach the ingress
  ([ADR-065](../backend-architecture/adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)).
  A refused request from anything else got in through a peer that is too
  wide.

## Fix it

- **A secret out of step.** Follow [`docs/secrets.md`](../secrets.md)'s
  rotation for the notification secret from the step that was skipped; its
  order exists so that both values are accepted while the provider changes.
  Deliveries refused in the gap are sent again by the provider.
- **A clock.** Fix the node's time source. Nothing in Payments widens the
  window, and a wider one would accept a replay.
- **Another caller.** Narrow the peer. The address's own window
  (`NotificationIngressOptions.AddressPermitLimit`) already bounds what it
  costs, so this is hygiene before it is an emergency.

## Closing it

The alert clears when the window holds fewer refusals than its floor or
fewer than `taken`. **A quiet hour clears it too**: with no payments, nothing
is delivered and nothing refused. Close on step 4 of the rotation's own
confirmation, `taken` counting again for the channel while `refused` stays
flat, and on `settled` falling back, which is the loop no longer doing the
ingress's work.
