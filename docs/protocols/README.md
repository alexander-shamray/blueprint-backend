# Neutral protocols

The wire formats this platform speaks to a third party's stand-in, written
down once. A simulator in this repository serves each one; an adopter's
connector serves it in front of a real system (ADR-234). This file owns the
rules every protocol here shares; each protocol's document owns its routes
and bodies.

| Protocol | Document | Spoken by | Simulator |
|---|---|---|---|
| Payment provider, version 2 | [`payment-provider-v2.yaml`](payment-provider-v2.yaml) | `HttpPaymentProvider` | [`deploy/compose/psp-simulator/`](../../deploy/compose/psp-simulator/README.md) |
| Carrier, version 1 | [`carrier-v1.yaml`](carrier-v1.yaml) | `HttpCarrierGateway` | [`deploy/compose/carrier-simulator/`](../../deploy/compose/carrier-simulator/README.md) |
| Pricing service, version 1 | [`pricing-v1.yaml`](pricing-v1.yaml) | `HttpPricingStep`, `HttpReservationSettler` | [`deploy/compose/pricing-simulator/`](../../deploy/compose/pricing-simulator/README.md) |
| Receipt, version 1 | [`receipt-v1.yaml`](receipt-v1.yaml) | `HttpFiscalChannel` | [`deploy/compose/receipt-simulator/`](../../deploy/compose/receipt-simulator/README.md) |
| ERP exchange, version 1 | [`erp-exchange-v1.yaml`](erp-exchange-v1.yaml) | `HttpErpConnector` | [`deploy/compose/erp-simulator/`](../../deploy/compose/erp-simulator/README.md) |
| SMS provider, version 1 | [`sms-provider-v1.yaml`](sms-provider-v1.yaml) | `HttpSmsChannel` | [`deploy/compose/sms-simulator/`](../../deploy/compose/sms-simulator/README.md) |

Whatever serves the payment protocol is held to it by the conformance
suite, [`tests/Payments.Conformance.Tests/`](../../tests/Payments.Conformance.Tests/README.md):
the simulator in CI, and a connector from its own repository by the image
built from that project
([ADR-259](../backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)).
The carrier's is held the same way by
[`tests/Shipping.Conformance.Tests/`](../../tests/Shipping.Conformance.Tests/README.md)
([ADR-275](../backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).
The SMS provider's is held the same way by
[`tests/Notifications.Conformance.Tests/`](../../tests/Notifications.Conformance.Tests/README.md)
([ADR-285](../backend-architecture/adr/ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)).
A rule added to any of the three documents is a check added to its suite.
The pricing and receipt protocols have no conformance suite: the simulator of
each is held to it by its adapter's own tests, and a connector by nothing here
([ADR-347](../backend-architecture/adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md),
[ADR-357](../backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
The ERP exchange has none either: `tests/ErpSimulator.Tests` holds its simulator
to the document, and the document's widths and page sizes to the imports a page
is handed on to.

## Being Ordering's pricing service

Ordering prices what stands beside an order's goods by a rule of its own until a
deployment names a service: `Ordering__Pricing__Mode` as `External`, with
`Ordering__Pricing__BaseUrl` and `Ordering__Pricing__ApiKey`. Its chart renders
all three from `pricing.service.baseUrl` and the Secret
`pricing.service.apiKeySecretRef` names
([ADR-348](../backend-architecture/adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)).
The address and the key are held to what the carrier's are below:
`https` outside the Development environment, a path kept, no user name, query or
fragment, no redirect followed, and the key required and sent as
`Authorization: Bearer <key>`.

**A customer waits for each answer**, at the checkout and again as the order is
placed, so a service that is slow or down stops orders rather than delaying
them. How long Ordering waits is the document's `x-caller`.

**An order being placed is reserved, and every reservation is ended**, by a
commit or a release that a worker sends and nobody waits on. The service
therefore needs no timer to free what was never bought, and one that holds
nothing still answers all three calls
([ADR-352](../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

## Being Shipping's carrier

A deployment names its carrier by an address and a key, `Carrier__BaseUrl` and
`Carrier__ApiKey`, which its chart takes as `carrier.baseUrl` and the Secret
`carrier.apiKeySecretRef` names. Outside the Development environment:

- **The address is `https`.** Shipping does not start on an `http` one, because
  every request carries the key. The carrier's certificate has to chain to an
  authority the worker's image trusts and to name the address's host; Shipping
  presents no certificate of its own.
- **The key is required, and is sent as `Authorization: Bearer <key>`** on every
  request. Shipping starts in no environment without one, and cannot tell
  whether the carrier checks it; the conformance suite can.
- **The address may hold a path, which is kept**, and no user name, query or
  fragment. A redirect is not followed: it is a fault, as any answer the
  document does not give is.
- **It is a peer the chart's network policy can name**: by address ranges that
  do not move, or by its pods' labels for a connector in the cluster. The chart
  takes the peers as `networkPolicy.carrier.to` and does not render without one
  ([ADR-065](../backend-architecture/adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)).

A carrier that accepts two keys at once has its key rotated with no request
refused ([`docs/secrets.md`](../secrets.md)).

**Shipping polls, and a carrier never calls it.** How often, how many at once
and for how long are the document's `x-caller`, held to the constants Shipping
runs on. A carrier that only calls back needs a connector that keeps the events
it is sent and serves them to the read.

## Being Receipts' fiscal channel

A deployment names the channel that issues its receipts by
`Fiscal__BaseUrl` and `Fiscal__ApiKey`, and the seller they name by
`Fiscal__SellerName` and `Fiscal__SellerTaxId`. Receipts does not start without
all four. Its chart takes them as `fiscal.baseUrl`, the Secret
`fiscal.apiKeySecretRef` names, `fiscal.sellerName` and `fiscal.sellerTaxId`,
and the channel's peers as `networkPolicy.fiscal.to`, and does not render
without them
([ADR-357](../backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
The address and the key are held to what the carrier's are above: `https`
outside the Development environment, a path kept, no user name, query or
fragment, no redirect followed, and the key sent as
`Authorization: Bearer <key>`.

**A second channel** is `Fiscal__Channels__<name>__BaseUrl` and `__ApiKey`, and
`Fiscal__ByPaymentChannel__<payment channel>` names the one that payment
channel's sales go to. The first is called `default` and takes the rest. A
refund goes where its sale went, and each channel is only ever asked for the
receipts given to it. The chart takes both as `fiscal.channels` and
`fiscal.byPaymentChannel`
([ADR-363](../backend-architecture/adr/ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)).
State the map only once no pod of a version without it is running, and after
this, against Receipts' database:

```sql
UPDATE receipts.Receipts
SET FiscalChannel = 'default'
WHERE FiscalChannel IS NULL
    AND FirstAskedAt IS NOT NULL;
```

**Receipts asks again until it is answered**, for as long as
`Fiscal__GiveUpAge`, whose default is the document's `x-caller` `giveUpAfter`. A
jurisdiction that gives a time limit for a receipt sets it shorter than that
limit, so that a person hears of a receipt while there is time to issue it
another way.

**A connector in front of an operator that takes its time answers `202`** and
is asked again under the same key. It therefore keeps what each key came to.

## Being the platform's ERP connector

A deployment names its connector by `Exchange__Mode` as `Http`, with
`Exchange__BaseUrl` and `Exchange__ApiKey`, and says whose the products are by
`Exchange__Seller`
([ADR-367](../backend-architecture/adr/ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md),
[ADR-368](../backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
Exchange's chart takes them as `erp.baseUrl`, `erp.apiKeySecretRef` and
`erp.seller`, with the connector's peer in `networkPolicy.erp`, and renders the
mode from the first. The address and the key are held to what the carrier's are
above: `https` outside the Development environment, a path kept, no user name,
query or fragment, no redirect followed, and the key sent as
`Authorization: Bearer <key>`.

**A connector that offers stock offers documents too.** One that answers
`documents` as `false` is sent no sale: the sales of its locations wait, each
asked for again at the pace a failure is, and the goods stay committed
([ADR-370](../backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).

**The platform polls, and a connector never calls it.** A connector that is
down is a read that failed, and is asked again from the cursor held. How often,
and how much of an answer is read, are the document's `x-caller`.

**What a connector has to be able to say is `documentsThrough`**: the last sale
a stock figure already counts. The platform goes on subtracting every sale after
that one, so a number too high sells goods twice and one too low hides them. A
connector that cannot say it offers no stock flow.

**A sale is sent once, when its order is packed**, with what was packed. An
order cancelled before that is never heard of, and one cancelled after is a
status of its document. A connector remembers a location's numbers, with what
each came to, for as long as the ERP keeps the sale.

**One location is sent one thing at a time**, its documents by number and then
the statuses it is owed. Numbers may have gaps: a document refused before it was
sent took one.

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

Version 2 of the payment protocol gained the read by a start's key as an
optional operation behind an optional capability, which a channel that does
not state it is never asked for
([ADR-253](../backend-architecture/adr/ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)).

Version 1 of the pricing protocol gained its three reservation operations in
place, though a peer without them is refused every order: no peer was deployed
to lack them
([ADR-352](../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

Version 2 of the payment protocol states two rules it was silent on: a start
repeated with the nil UUID for its payer is the same start, and a `redirect`
action is an https address with no userinfo. Payments already sent such a
repeat, and no peer was deployed to refuse it or to name another address.

## Changing a key

An idempotency key is part of the protocol: the peer remembers it. A
release that changes how a key is built can send one operation twice under
two keys, when a message whose first attempt reached the peer under the old
key is redelivered to the new version. Such a release is made with the
consuming endpoint stopped until none of its messages is in flight. For
Payments those are the endpoints whose consumers call the provider
(ADR-070), `payments-events`, `payments-commands` and
`payments-amendment-events`. Version 2 changed the key that opens a payment from
`authorise:{OrderId}` to `start:{OrderId}`.

Shipping's two, `book:{ShipmentId}` and `cancel:{ShipmentId}`, are repeated
from its table and not from a queue, so stopping the host drains nothing. A
release that changes one is made with `shipping-events`, which records every
cancellation, and `shipping-packing-events`, which records every shipment
(ADR-314), both stopped (ADR-113) and `fulfilment-worker` left
running until no shipment is pending and no cancellation is unanswered; the
endpoints start again once no pod of the old version is left.

Receipts' one, `receipt:{ReceiptId}`, is repeated from its table too, and a
changed one issues a second fiscal receipt for one sale. A release that changes
it is made with the host stopped once no receipt that has been asked for is
still `Pending`.

A key for an act the peer was never sent before is not a changed key. The
void of a payment authorised after its order's cancellation has one of its
own, since the cancellation's void spent the order's on the same payment
([ADR-255](../backend-architecture/adr/ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).
