# Payment provider simulator

[§3.1](../../../docs/backend-architecture/03-bounded-contexts.md)'s payment
provider, simulated: a WireMock.Net server loaded with the mappings in
`mappings/`, which the adapter's own tests and this Compose unit both read.
It serves the neutral payment protocol, version 2, which
[`docs/protocols/payment-provider-v2.yaml`](../../../docs/protocols/payment-provider-v2.yaml)
owns; this file is what a person at the keyboard needs.

## Scripted amounts

A payment's course is scripted by the last two digits of the amount's minor
units when it is opened, and `ProtocolDocumentTests` holds this table to
the mappings:

| Minor units | Opening a payment answers | Later |
|---|---|---|
| `01` | 402 `card_declined` | |
| `02` | 402 `insufficient_funds` | |
| `03` | 201 `action_required`, a `redirect` | a read answers `pending` |
| `04` | 201 `action_required`, a `display` | a read answers `pending` |
| `05` | 503 | |
| `06` | 201 `captured` | a read answers `captured` |
| `07` | 201 `authorised` | a capture is declined, `capture_expired` |
| `08` | 201 `authorised` | a refund is only `accepted` |
| `09` | 201 `authorised`, after a delay past the adapter's total | |
| any other | 201 `authorised` | |

Every other call succeeds: a capture and a void answer 200, a refund 201
`succeeded`, and `GET /v2/capabilities` offers every capability.

The reference is `psp_`, the two digits and `_` where the scenario has a
later step, and the request's `Idempotency-Key` header, templated from the
request, so a replay of the same key answers the same reference and the
later routes can tell the scenario from the reference alone.

## What it does not do

The server keeps no state. A read answers fixed figures whatever was
opened, a payment waiting on the customer never gets its verdict, an
accepted refund never settles, and nothing is ever sent to Payments'
notification ingress. A reference of `psp_unknown` reads as 404.

So an order whose total ends in `03` or `04` leaves its payment pending in
Payments, its action readable at `GET /api/v1/payments/{orderId}/action` by
the customer who placed it, until the saga's payment wait lapses and cancels
the order
([ADR-235](../../../docs/backend-architecture/adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)).

To see that payment approved instead, be the provider: post a signed
notification to Payments' own port, since the ingress is not the gateway's
([ADR-241](../../../docs/backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
The reference is the `Reference` column of the order's row in
`payments.PaymentIntents`, the secret is Compose's
`local-dev-notification-secret`, and the signature is the one
[`docs/protocols/README.md`](../../../docs/protocols/README.md) describes:

```bash
body='{"eventId":"evt_local_1","reference":"<reference>","kind":"authorised","amountMinor":<minor units>,"currency":"<currency>","occurredAt":"2026-12-05T10:00:00Z"}'
stamp=$(date +%s)
signature=$(printf '%s.%s' "$stamp" "$body" \
    | openssl dgst -sha256 -hmac local-dev-notification-secret -r | cut -d' ' -f1)
curl -i http://localhost:5104/v1/payments/notifications/default \
    -H "X-Signature-Timestamp: $stamp" -H "X-Signature: $signature" \
    -H 'Content-Type: application/json' --data-binary "$body"
```

A `204` is the notification taken; the same request again is a `204` too
and changes nothing. An amount or currency that is not the intent's is
taken, logged as `mismatch` and applied to nothing.

The server's own view is at `http://localhost:5190/__admin/mappings` and
`/__admin/requests`.
