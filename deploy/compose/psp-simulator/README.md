<!-- Removed with: Payments -->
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

Two references no Start here answers script a refund of a payment that
reads captured, for a suite that seeds the reference: a refund of
`psp_06_08…` is only `accepted`, and one of `psp_06_09…` is declined as
`refund_window_closed`.

The reference is `psp_`, the two digits and `_` where the scenario has a
later step, and the request's `Idempotency-Key` header, templated from the
request, so a replay of the same key answers the same reference and the
later routes can tell the scenario from the reference alone.

## Scripted start keys

`GET /v2/starts/{key}`, the read by a start's key, answers 404 for every
key: the server keeps nothing a Start opened. A key ending `0a17` answers an
authorised payment and one ending `0c17` a captured one, each under the
reference `psp_` and the key, so an order whose identifier ends so is one
its provider holds a payment for.

## What it does not do on its own

The server sends nothing by itself. A read answers fixed figures whatever
was opened, a payment waiting on the customer gets no verdict until one is
reported, an accepted refund does not settle until its verdict is reported,
and a reference of `psp_unknown` reads as 404.

It is held to the protocol by the conformance suite,
[`tests/Payments.Conformance.Tests/`](../../../tests/Payments.Conformance.Tests/README.md),
whose `simulator.profile.json` names the amounts above and the three rules
these mappings cannot keep, each with its reason
([ADR-259](../../../docs/backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)).
A mapping that changes a course a profile amount selects is a change to
that profile too, and the suite fails until it is made.

So an order whose total ends in `03` or `04` leaves its payment pending in
Payments, its action readable at `GET /api/v1/payments/{orderId}/action` by
the customer who placed it, until the saga's payment wait lapses and cancels
the order
([ADR-235](../../../docs/backend-architecture/adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)).

## Reporting a verdict

To see that payment approved or declined instead, be the provider with the
console beside the simulator
([ADR-249](../../../docs/backend-architecture/adr/ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md)),
from the repository's root while Compose runs:

```bash
dotnet run --project tools/psp-simulator -- authorise
dotnet run --project tools/psp-simulator -- decline --reason card_declined
dotnet run --project tools/psp-simulator -- authorise --reference <reference>
```

With no reference it takes the newest start the simulator answered
`action_required`; a reference is the `Reference` column of the order's row
in `payments.PaymentIntents`. It reads the start's amount and currency from
the server's request log, signs the notification as
[`docs/protocols/payment-provider.md`](../../../docs/protocols/payment-provider.md) describes
and posts it to Payments' own port, since the ingress is not the gateway's
([ADR-241](../../../docs/backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
Once Payments answers `204`, a read of that reference here answers the
verdict too. It exits 0 when the notification was taken, 1 when it was not
or nothing was found to report on, and 2 on a line or an address it does
not take.

## Settling an accepted refund

A refund the server answered `accepted` stays so in Payments, which checks
it on its reconciliation loop and reads here that nothing changed, until
the console says what became of it
([ADR-258](../../../docs/backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)):

```bash
dotnet run --project tools/psp-simulator -- refund-succeeded
dotnet run --project tools/psp-simulator -- refund-failed --refund <refund id>
```

With no refund id it takes the newest refund the simulator answered
`accepted`; an id is the `RefundId` column of the refund's row in
`payments.Refunds`, which is the id the adapter sent. It reads the refund's
payment, amount and currency from the server's request log and reports
`refund_succeeded` or `refund_failed` signed, with that id. Once Payments
answers `204`, a read of the payment here lists the refund as `succeeded`
or `failed` beside what the read answered before, so the loop reads the
same verdict. The exit codes are the ones above.

## Addresses

It defaults to Compose's published ports and secret, and reads
`PSP_SIMULATOR_URL`, `PAYMENTS_URL`, `PSP_CHANNEL` and
`PSP_NOTIFICATION_SECRET` where those differ. A restart of the server
empties its log, so a start made before it cannot be reported on.

The server's own view is at `http://localhost:5190/__admin/mappings` and
`/__admin/requests`.
