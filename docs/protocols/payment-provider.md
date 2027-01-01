<!-- Removed with: Payments -->
# Being a payment channel

**Whatever serves the protocol is held to it by the conformance suite**,
[`tests/Payments.Conformance.Tests/`](../../tests/Payments.Conformance.Tests/README.md)
([ADR-259](../backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)).

## Signing a notification

A channel that reports a change calls Payments back, and signs the call
with the channel's notification secret:

1. `X-Signature-Timestamp` is the Unix time in seconds, as decimal digits.
2. The signed bytes are that header's text, one full stop, and the raw
   request body, byte for byte as sent.
3. `X-Signature` is the HMAC-SHA256 of the signed bytes under the secret's
   UTF-8 bytes, in lower-case hexadecimal.

`NotificationSigner` in `tools/psp-simulator` is a sender's copy of these
steps, the one the simulator's console and the tests both sign with
([ADR-249](../backend-architecture/adr/ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md)).

The receiver refuses a request whose signature does not match, whose
timestamp is more than `NotificationSignature.Window` from its own clock in
either direction, or that carries either header more than once. It compares
in constant time and gives the caller no reason. A channel with no secret
configured accepts nothing, and one with a previous secret beside the
current accepts either, which is how a secret is rotated
([`docs/secrets.md`](../secrets.md)).

The call is `POST /v1/payments/notifications/{channel}` on Payments' own
host
([ADR-241](../backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
and what it answers is the whole of what a sender is told:

| Answer | Meaning | What the sender does |
|---|---|---|
| `204` | Taken, whether it changed anything or was a repeat | Nothing more |
| `401` | Refused, with no reason | Check the secret and the clock, then send it again |
| `409` | Signed, but the reference is not one this host holds yet | Send it again later |
| `413` | The body is over `NotificationEndpoints.MaxBodyBytes` | Nothing |
| `429` | The address sending, or the channel once signed, has used its window | Send it again later |

A channel collected on delivery has no provider and speaks this call alone
([ADR-271](../backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).
Its body is the protocol's `Notification`, with the order's id as `reference`,
in lower case with its hyphens, and one of four kinds. An order's second
payment, or a later one, adds a hyphen and its sequence, `{order}-{sequence}`
([ADR-372](../backend-architecture/adr/ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)),
and a later attempt at its first payment adds `-a` and its number, `{order}-a{attempt}`
([ADR-413](../backend-architecture/adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)):

| `kind` | When | `amountMinor` |
|---|---|---|
| `captured` | Money was collected for the order, once, and not again for a balance | What was collected, up to what was due |
| `declined` | The customer did not pay; `reason` may say why, and a later `captured` is still taken | `0` |
| `refund_succeeded` | A person returned the refund `refundId` names | That refund's amount |
| `refund_failed` | That refund will not be made | That refund's amount |

One worked example, which `NeutralProtocolTests` asserts:

| | |
|---|---|
| Secret | `not-a-real-secret` |
| `X-Signature-Timestamp` | `1796378400` |
| Body | `{"eventId":"evt_1","reference":"psp_1","kind":"authorised","amountMinor":4210,"currency":"EUR","occurredAt":"2026-12-04T10:00:00Z"}` |
| `X-Signature` | `f3c595387489967d5d5891fc35f5c1e115babb130dc4dc95250d0bdd7f25f3c6` |

## Its versions

Version 1 went with its last caller, since nothing outside the repository ever
spoke it.

Version 2 of the payment protocol gained the read by a start's key as an
optional operation behind an optional capability, which a channel that does
not state it is never asked for
([ADR-253](../backend-architecture/adr/ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)).

Version 2 of the payment protocol states two rules it was silent on: a start
repeated with the nil UUID for its payer is the same start, and a `redirect`
action is an https address with no userinfo. Payments already sent such a
repeat, and no peer was deployed to refuse it or to name another address.

## Its keys

A release that changes how a key is built is made with the endpoints whose
consumers call the provider stopped (ADR-070): `payments-events`,
`payments-commands` and `payments-amendment-events`. Version 2 changed the key
that opens a payment from `authorise:{OrderId}` to `start:{OrderId}`.

The void of a payment authorised after its order's cancellation has a key of
its own, since the cancellation's void spent the order's on the same payment. It
is an act the provider was never sent before, so its key is not a changed one
([ADR-255](../backend-architecture/adr/ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).
