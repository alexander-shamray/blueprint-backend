# Runbook — reconciliation faulting

| | |
|---|---|
| Alert | `PaymentReconciliationFaulting`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | For the alert's `for`, a channel's checks came to `fault` more often than to every other outcome together |
| Signal | `payments.reconciliation`, from `ReconciliationMetrics`, `src/Services/Payments/Payments.Infrastructure/Reconciliation` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Payments ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Payments' worker asks a provider about each payment nobody has reported on
([ADR-252](../backend-architecture/adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)),
and on this channel most of those questions are ending in an exception or a
refusal instead of an answer. A check that faults leaves the payment as it
was and backs its row off. **A customer whose notification was lost is not
found while this lasts**: their payment stays pending and their order ends
at its payment timeout, paid or not.

The worker has no bus, so nothing it fails at reaches an error queue. This
count and the worker's log are the only places the fault is said.

## What is *not* affected

- **Payments whose notification arrives.** The ingress is the API's and
  does not ask the provider anything.
- **New authorisations**, unless the cause is the provider itself: they run
  on the API over the bus, and when the provider is down for them the
  `payments-commands_error` queue says so
  ([`error-queue.md`](error-queue.md)).
- **Other channels.** The count is per channel, and each has its own client
  and its own circuit
  ([ADR-234](../backend-architecture/adr/ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)).

## Telling a provider that is down from a worker that cannot reach it

The worker and the API dial the same provider with the same key from two
pods behind two NetworkPolicies. A provider that is down fails both; a
worker that cannot reach it fails one, silently.

```promql
sum by (service_name, channel) (increase(payments_provider_unavailable_total[30m]))

sum by (channel, outcome) (increase(payments_reconciliation_total[30m]))
```

| `payments.provider.unavailable` | What it is |
|---|---|
| Rising for `Payments.Api` and `Payments.Worker` | The provider, or the path both share |
| Rising for `Payments.Worker` alone | The worker's own egress, address or key |
| Flat for both, with `fault` still rising | Not the provider at all: the check is refused or throws before a call is made |

## Find the cause

The worker logs every faulted check, with the order's id and the channel:

```logql
{service_name="Payments.Worker"}
  |~ "Reconciling the payment for order .* (failed|was refused)"
```

*"… failed; the row backs off"* carries the exception, in the entry's
`exception_message` field and not in the line (§13.4):

| The exception says | The cause |
|---|---|
| *The provider did not answer within the budget* | The provider is slow or unreachable from this pod: `networkPolicy.paymentProvider` and `paymentProvider.baseUrl` in `deploy/helm/payments-worker/values.yaml` |
| *The provider answered … after every retry* | The provider is answering with the status the message names, one the adapter's pipeline had already retried |
| *The provider answered a read with …* | The status the message names is one no retry changes. A 401 or a 403 is a key the provider refuses: the worker mounts it from `paymentProvider.apiKeySecretRef` |
| *has an open circuit* | The channel's circuit opened on the faults above and is refusing calls unsent; find the first one |
| *No payment channel named … is configured* | A payment names a channel this host no longer holds. Neither host refuses to start on that: the API logs *"Open payments name channel …, which Payments:Channels does not configure"* once as it starts and runs on, and the worker does not check it |
| Anything else | A defect in the check itself and not the provider's answer: take the stack trace to the service's owner |

*"… was refused with …; the row backs off"* names an error code and no
exception: the check's own command refused, which is a defect or a row in a
state the code does not expect. Read the payment by its order id in
`payments.PaymentIntents` before anything else.

## Fix it

- **The provider.** Wait for it, and tell whoever owns the relationship.
  The rows back off to `ReconciliationOptions.MaxInterval` and are asked
  again on their own.
- **The worker's egress, address or key.** Make its chart's values match the
  API's and upgrade the release; the two charts read one Secret.
- **A dropped channel.** Put the channel back in the worker's configuration
  until no payment in `payments.PaymentIntents` with a `NextCheckAt` names
  it:

  ```sql
  SELECT i.Channel, Payments = COUNT(*)
  FROM payments.PaymentIntents i
  WHERE i.NextCheckAt IS NOT NULL
  GROUP BY i.Channel;
  ```

Switching `payments-reconciliation` off
([ADR-113](../backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md))
stops the faults and the alert and fixes nothing: it is for a provider that
asks not to be called, and its bound is `ReconciliationOptions.CancelledGrace`.

## Closing it

The alert clears when a window holds no more faults than answers. **A loop
that is switched off or has nothing due clears it as well**, so read the
second query above: close when the channel's checks are coming to `pending`,
`settled` and the rest again, and the rows that backed off have been asked.
