# Neutral protocols

The wire formats this platform speaks to a third party's stand-in, written
down once. A simulator in this repository serves each one; an adopter's
connector serves it in front of a real system (ADR-234). This file owns the
rules every protocol here shares; each protocol's document owns its routes
and bodies, and its page what a deployment is asked for.

| Protocol | Document | Its page | Spoken by | Simulator |
|---|---|---|---|---|
| Payment provider, version 2 | [`payment-provider-v2.yaml`](payment-provider-v2.yaml) | [`payment-provider.md`](payment-provider.md) | `HttpPaymentProvider` | [`deploy/compose/psp-simulator/`](../../deploy/compose/psp-simulator/README.md) |
| Carrier, version 1 | [`carrier-v1.yaml`](carrier-v1.yaml) | [`carrier.md`](carrier.md) | `HttpCarrierGateway` | [`deploy/compose/carrier-simulator/`](../../deploy/compose/carrier-simulator/README.md) |
| Pricing service, version 1 | [`pricing-v1.yaml`](pricing-v1.yaml) | [`pricing.md`](pricing.md) | `HttpPricingStep`, `HttpReservationSettler` | [`deploy/compose/pricing-simulator/`](../../deploy/compose/pricing-simulator/README.md) |
| Receipt, version 1 | [`receipt-v1.yaml`](receipt-v1.yaml) | [`fiscal-channel.md`](fiscal-channel.md) | `HttpFiscalChannel` | [`deploy/compose/receipt-simulator/`](../../deploy/compose/receipt-simulator/README.md) |
| ERP exchange, version 1 | [`erp-exchange-v1.yaml`](erp-exchange-v1.yaml) | [`erp-connector.md`](erp-connector.md) | `HttpErpConnector` | [`deploy/compose/erp-simulator/`](../../deploy/compose/erp-simulator/README.md) |
| SMS provider, version 1 | [`sms-provider-v1.yaml`](sms-provider-v1.yaml) | [`sms-provider.md`](sms-provider.md) | `HttpSmsChannel` | [`deploy/compose/sms-simulator/`](../../deploy/compose/sms-simulator/README.md) |

Whatever serves a protocol is held to it by a conformance suite, where the
protocol's page names one: the simulator in CI, and a connector from its own
repository by the image built from that project. A rule added to such a
document is a check added to its suite. A protocol without one has its
simulator held to it by this repository's own tests, and a connector by
nothing here.

## The address and the key

A deployment names a third party by an address and a key. Outside the
Development environment each service holds both to the same rules, whichever
protocol it speaks:

- **The address is `https`**, because every request carries the key, and a host
  does not start on an `http` one. The certificate has to chain to an authority
  the caller's image trusts and to name the address's host; the caller presents
  no certificate of its own.
- **The key is required, and is sent as `Authorization: Bearer <key>`** on every
  request.
- **The address may hold a path, which is kept**, and no user name, query or
  fragment. A redirect is not followed: it is a fault, as any answer the
  document does not give is.

## Changing a version

A change a deployed peer could not read — a removed or renamed member, a
new required one, a status given another meaning — is a new version: a new
path prefix and a new document beside the old. The old version is served
for one release after its last caller in this repository is gone, unless
nothing outside the repository ever spoke it, in which case it goes with
that caller. Version 1 of the payment protocol went that way. An added
optional member, or a new value a reader is already required to refuse, is
not a new version. Nor is an added operation whose absence a deployed peer
already answers in a way the caller reads as nothing yet, as the SMS
provider's status read takes a `404` or a `405`
([ADR-294](../backend-architecture/adr/ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)).
Nor is a figure moved in a document's `x-caller` that only
paces the caller. One that bounds an answer, as the carrier's `maxAnswerBytes`
and `clockSkew` do, is a new version when it is lowered: a deployed peer may
already send what the new figure refuses.

## Changing a key

An idempotency key is part of the protocol: the peer remembers it. A
release that changes how a key is built can send one operation twice under
two keys, when a message whose first attempt reached the peer under the old
key is redelivered to the new version. Such a release is made with the
consuming endpoint stopped until none of its messages is in flight. A key for
an act the peer was never sent before is not a changed key.
