# The Payments charts

`payments-worker` runs on this chart's schema. It is a worker with no Service and
no broker, rolled in place because nothing arrives at it for a rung to judge, and
it is installed after `payments-api` and at the tag that one serves (ADR-250).

The provider's address has no default a cluster could use: §3.2's provider is a
real third party and Compose's simulator is not one.

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
payments:
  paymentProvider:
    # §3.2's provider, per cluster. An absolute HTTPS address;
    # `commerce.requireUrl` says what the chart refuses.
    baseUrl: &psp https://psp.staging.example.com/
payments-worker:
  paymentProvider:
    # The same address, which the reconciliation asks (ADR-252).
    baseUrl: *psp
```

## A payment channel's notifications

A channel reports what became of a payment by calling Payments, and that
call is not the gateway's: `payments-admin` forwards `GET` alone, and
`payments-refund` one other path
([ADR-241](../../../docs/backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
Whatever delivers it in a deployment, a connector that speaks a real
provider's dialect or an ingress of the deployment's own, is a workload
ADR-065's fence must be told about, so Payments' `networkPolicy.ingressFrom`
gains it beside the gateway:

```yaml
payments:
  networkPolicy:
    ingressFrom:
      - { workload: gateway, port: http }
      - { workload: psp-connector, port: http }
  paymentProvider:
    notificationSecretRef: { name: payments-provider, key: notification-secret }
```

A deployment with more than one channel states `paymentProvider.channels`
instead, a map by channel name, and `paymentProvider.defaultChannel` for the
one a new intent opens on; each entry takes `baseUrl`, `apiKeySecretRef`, and
the optional `notificationSecretRef`, `notificationSecretPreviousRef`,
`returnUrl`, `description` and `locale`. The flat keys, those three texts
among them, render the one channel `default`; the flat address, a flat
notification reference or a flat text stated beside the map is refused, and
a flat key reference is ignored.
`networkPolicy.paymentProvider` opens the port each address dials. A
channel's name is the host's, but for `__` and a
`_` at either end, which the chart refuses (ADR-251).

**`payments-worker` states the same channels**, because its reconciliation
asks each payment's own channel and cannot ask one it was not given (ADR-252).
The rollout refuses either release while the two differ in `baseUrl`,
`channels`, `defaultChannel` or `apiKeySecretRef` (ADR-125), so a channel
added, changed or removed is stated in both releases' values, the
notification references inside the map included; the flat ones are the API's
alone:

```yaml
payments:
  paymentProvider: &channels
    defaultChannel: card
    channels:
      card:
        baseUrl: https://psp.example.com/
        apiKeySecretRef: { name: card-psp, key: api-key }
        notificationSecretRef: { name: card-psp, key: notification-secret }
        returnUrl: https://shop.example.com/return
        locale: en
payments-worker:
  paymentProvider: *channels
```

A release installed from a chart that shipped no `channels` or
`defaultChannel` holds neither path, which is not the empty default the
other would roll with, so the first rollout of either is refused. Stating
`channels: {}` and `defaultChannel: ""` in the other release's values, where
it is on the flat form, settles it for both.

A channel collected on delivery is `kind: on-delivery` and its
`notificationSecretRef`, which is required there, and the chart refuses an
address, a key or a presentation setting beside it. It dials nobody, so it
opens no port, and whatever reports its collections is admitted by
`networkPolicy.ingressFrom` as above
([ADR-271](../../../docs/backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)):

```yaml
payments:
  paymentProvider: &channels
    defaultChannel: cash
    channels:
      cash:
        kind: on-delivery
        notificationSecretRef: { name: cash-reports, key: notification-secret }
payments-worker:
  paymentProvider: *channels
```

A channel that is being retired, or that customers are not to choose, states
`offered: false` in the map and keeps everything else it states. Payments
already open on it go on; `GET /v1/payments/channels` leaves it out, and a new
payment on it is declined. The default channel cannot be one, so
`defaultChannel` is moved first or in the same change, and the chart accepts
`true` or `false` alone
([ADR-435](../../../docs/backend-architecture/adr/ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)).
A captured payment still needs its channel for a refund, so the entry is
removed only once nothing on it will be refunded or is still to be collected.

The secret is a reference, as the provider's key is, and
[`docs/secrets.md`](../../../docs/secrets.md) has its rotation, which is the
one credential here a restart does not finish.
