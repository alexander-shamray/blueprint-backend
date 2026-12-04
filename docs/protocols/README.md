# Neutral protocols

The wire formats this platform speaks to a third party's stand-in, written
down once. A simulator in this repository serves each one; an adopter's
connector serves it in front of a real system (ADR-233). This file owns the
rules every protocol here shares; each protocol's document owns its routes
and bodies.

| Protocol | Document | Spoken by | Simulator |
|---|---|---|---|
| Payment provider, version 2 | [`payment-provider-v2.yaml`](payment-provider-v2.yaml) | `HttpPaymentProvider` | [`deploy/compose/psp-simulator/`](../../deploy/compose/psp-simulator/README.md) |

## Signing a notification

A channel that reports a change calls Payments back, and signs the call
with the channel's notification secret:

1. `X-Signature-Timestamp` is the Unix time in seconds, as decimal digits.
2. The signed bytes are that header's text, one full stop, and the raw
   request body, byte for byte as sent.
3. `X-Signature` is the HMAC-SHA256 of the signed bytes under the secret's
   UTF-8 bytes, in lower-case hexadecimal.

The receiver refuses a request whose signature does not match, whose
timestamp is more than `NotificationSignature.Window` from its own clock in
either direction, or that carries either header more than once. It compares
in constant time and gives the caller no reason. A channel with no secret
configured accepts nothing.

One worked example, which `NotificationSignatureTests` asserts:

| | |
|---|---|
| Secret | `not-a-real-secret` |
| `X-Signature-Timestamp` | `1796378400` |
| Body | `{"eventId":"evt_1","reference":"psp_1","kind":"authorised","amountMinor":4210,"currency":"EUR","occurredAt":"2026-12-04T10:00:00Z"}` |
| `X-Signature` | `f3c595387489967d5d5891fc35f5c1e115babb130dc4dc95250d0bdd7f25f3c6` |

## Changing a version

A change a deployed peer could not read — a removed or renamed member, a
new required one, a status given another meaning — is a new version: a new
path prefix and a new document beside the old. The old version is served
for one release after its last caller in this repository is gone, unless
nothing outside the repository ever spoke it, in which case it goes with
that caller. Version 1 of the payment protocol went that way. An added
optional member, or a new value a reader is already required to refuse, is
not a new version.

## Changing a key

An idempotency key is part of the protocol: the peer remembers it. A
release that changes how a key is built can send one operation twice under
two keys, when a message whose first attempt reached the peer under the old
key is redelivered to the new version. Such a release is made with the
consuming endpoint stopped until none of its messages is in flight. For
Payments that is the endpoint `ProviderKillSwitch` guards. Version 2
changed the key that opens a payment from `authorise:{OrderId}` to
`start:{OrderId}`.
