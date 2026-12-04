# Payments: acquiring through a neutral provider protocol — design

Date: 2026-12-04. Status: draft for the owner's approval. Frozen at write
time; where this document and the blueprint disagree, the blueprint wins,
and the PRs that follow amend the chapters and record the ADRs named in
section 12. This spec extends
[`2026-09-18-payments-service-design.md`](2026-09-18-payments-service-design.md)
and reverses four of the absences its section 15 lists.

## 1. Intent

An adopter who sells for real has to take money through an acquirer: the
customer is sent to a hosted page or shown a code, pays there, and the
acquirer tells the merchant afterwards. Payments today cannot express that.
It asks its provider one synchronous question and records a terminal answer.

This design gives Payments the whole acquiring lifecycle — a payment that
waits on the customer, a notification from the provider, capture, and
refunds — without the backend learning the name of any country, bank or
provider. The reference stays provable end to end against a simulator.

The first adopter is a separate product repository (a dark store, launching
in Kazakhstan, with Russia as a second market). It deploys this repository's
images unchanged and puts one small connector service per real provider
beside them. That adopter is why the work is done now; nothing in this
repository names it.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. A payment may need a customer action (a redirect, or a code to display)
   and stay pending until the provider reports the outcome.
2. Payments accepts provider notifications authenticated by signature,
   and reconciles by asking the provider when a notification is lost.
3. Capture is a step of its own, with an amount that may be lower than the
   amount authorised. A provider that charges in one step is expressible.
4. Refunds are commands: full or partial, several per payment, each with its
   own identity and outcome.
5. More than one provider can be configured at once, each as a named
   channel.
6. The provider protocol is a published, versioned document with a
   conformance suite that a simulator and any connector both pass.
7. Everything a synchronous provider does today keeps working.

**Non-goals.**

- A tax model, price breakdown or fiscal receipt: the next spec.
- The customer choosing a payment method at checkout. The intent records
  its channel so that routing can be added without a migration; the channel
  is the configured default until then.
- Cash or card on delivery, saved cards, recurring charges, instalment
  plans as a platform concept (a hosted page may still offer them),
  payouts, chargeback handling beyond recording the provider's report.
- The checkout screen in `blueprint-frontend`. The action read it calls is in
  scope; the screen is a separate issue in that repository.
- Any real provider adapter.

**Anti-goals.** Each of these would make the work a failure even if it ran.

- A type, option, route or document here names a country, bank or provider.
- Card data reaches the platform (ADR-053 stands unchanged).
- A payment URL, code or any bearer value travels on the broker or is
  logged.
- Money moves twice for one order because a notification and a
  reconciliation, or two deliveries of either, both applied.
- The neutral protocol is shaped by one provider so that a second one
  needs a protocol change.

## 3. Constraints

- The operating contract in `docs/change-locality.md`, the style guide,
  exact package pins and warnings-as-errors.
- ADR-028: `AuthorisePayment` carries no subject. ADR-035: events carry
  identifiers, never personal data. ADR-049: a cancellation Payments has
  recorded declines the next authorisation. ADR-058 to ADR-061: every write
  endpoint is keyed or declares its retry safety.
- ADR-012 and ADR-026: contracts are versioned by namespace and a consumer
  runs a release ahead of its producer. Changes to `Payments.V1` are
  additive, or they are a `V2`.
- ADR-030: authorisation is deny by default. The gateway has one anonymous
  route today and this design adds none (section 7).
- ADR-049 and ADR-218 place the provider call inside the transaction and
  the order's lock. That placement stays for capture, void and refund,
  which are short calls. It is superseded for Start only (sections 5 and
  12), because Start may hand back a wait on a person.
- ADR-051: the buyer's order read makes no synchronous call. It is not
  touched: the action read is its own route (section 7).
- The messaging gate: every new contract has its row in Appendix E.1.1.

## 4. Approaches

### 4.1 Where a real provider's code lives

1. **Connector services (chosen).** Payments speaks one neutral HTTP
   protocol. The simulator implements it; an adopter runs a connector per
   real provider that translates it. Provider notifications arrive at the
   connector, which verifies the provider's own signature and forwards a
   neutral, signed notification. Backend images are deployed unchanged, a
   provider is a configuration entry, and one conformance suite covers the
   simulator and every connector. The cost is one in-cluster hop and one
   more deployable per provider.
2. **In-process adapters.** The port is published as a package and the
   adopter builds its own Payments host with adapters inside. No extra hop;
   the adopter rebuilds a service this repository's gates no longer cover
   and is bound to its internal versions.
3. **A fork.** Rejected: the copies diverge at the first fix.

The owner chose 1 and asked that 2 stay cheap to reach later. Section 10
states what keeps it cheap. The hop is not where the time goes: an
in-cluster call costs low single-digit milliseconds against a provider
call of hundreds.

### 4.2 How Payments learns the outcome

1. **Notification first, reconciliation behind it (chosen).** The
   notification is the fast path. A polling worker asks the provider about
   intents that have stayed pending past a threshold, so a lost
   notification costs a delay and not an order.
2. **Polling only.** No anonymous route, but every payment waits a polling
   interval and each pending payment costs provider calls.
3. **Notification only.** Simplest, and a single dropped notification ends
   in the saga's payment timeout on an order the customer paid for.

### 4.3 The pending state

The earlier spec rejected a `Pending` intent as machinery for a simulator.
That reasoning no longer holds: a customer action cannot complete inside a
transaction. `Pending` is adopted. The synchronous verdict stays as the
case where the provider answers at once.

## 5. The lifecycle

```text
AuthorisePayment
      |
      v
   Pending --(action required: customer pays at the provider)--+
      |                                                         |
      | immediate verdict        notification or reconciliation |
      v                                                         v
  Declined    Cancelled <-- order cancelled      Authorised --> Captured
                              while pending           |             |
                                                      v             v
                                                   Voided     Refund(s)
```

- **Open.** On `AuthorisePayment` Payments records a `Pending` intent and
  commits, then asks the provider to start the payment. The provider
  answers `Authorised`, `Captured` (a one-step provider), `Declined`, or
  `ActionRequired` with a reference, an action and an expiry. The call is
  made outside the row lock and its answer is applied in a second, short
  transaction; the idempotency key `start:{OrderId}` makes a repeat safe.
  A `Pending` intent that has no provider reference after a configured
  age — the process died between the commit and the call — has Start
  issued again under the same key by the reconciliation worker. Start
  carries the order id, the payer id, the amount and currency, and three
  values rendered from the channel's options: a return URL, a description
  and a locale. No value in it comes from the client.
- **Customer action.** The action is one of two kinds: `redirect` (a URL
  the client opens) or `display` (an opaque payload the client renders as a
  code). Payments stores it with the intent. Payments publishes
  `PaymentActionRequired` carrying the order id, the kind and the expiry,
  and nothing a bearer could use. The customer's client reads the action
  itself from an authenticated endpoint (section 7).
- **Outcome.** A notification or a reconciliation moves the intent to
  `Authorised`, `Captured` or `Declined`, and Payments publishes
  `PaymentAuthorised` or `PaymentDeclined` exactly as today. The saga is
  not changed anywhere by this design: its fifteen-minute payment timeout
  is the one clock on the customer.
- **Cancellation.** `OrderCancelled` while `Pending` moves the intent to
  `Cancelled`, cancels the payment at the provider when a reference
  exists, and publishes `PaymentDeclined` with a reason code for
  cancellation, which is the verdict the saga's compensation is waiting
  on. After `Authorised` it voids, as today. After `Captured` it raises a
  full refund.
- **A late payment.** A payment reported authorised or captured for an
  intent that is `Cancelled` is voided or refunded at once. Payments does
  not publish `PaymentAuthorised` for it: the saga may be gone, and that
  event reaching no instance faults. Payments sends `FlagOrderForReview`
  to Ordering itself, with a new review reason. This is ADR-049's rule
  extended to an asynchronous verdict. The saga's existing escalation for
  an authorisation observed during compensation stays for the race it
  covers today.
- **Capture.** Payments consumes `ShipmentDispatched` and captures the
  total held in its own record of the order. The saga is finalised at
  that moment and takes no part. Payments also accepts
  `CapturePayment(OrderId, Amount)`, for an adopter whose final amount is
  settled earlier and differs from the order total; the amount is at most
  the authorised amount and a lower one releases the rest. Whichever
  arrives second finds the intent `Captured` and changes nothing. On a
  one-step provider the intent is already `Captured`: a capture for the
  same amount is a recorded no-op and a lower one becomes a partial
  refund of the difference. Payments publishes `PaymentCaptured` on
  success. On failure it publishes `PaymentCaptureFailed` and sends
  `FlagOrderForReview`; a shipment is never recalled.
- **Refund.** Payments accepts `RefundPayment(OrderId, RefundId, Amount,
  Reason)` from the broker and from an admin endpoint. A refund is
  `Requested`, then `Succeeded` or `Failed`; the provider may answer at
  once or by notification. The sum of non-failed refunds never exceeds the
  captured amount. `PaymentRefunded` gains the refund's identity as an
  additive field and is published on `Succeeded`.

## 6. The port and the neutral protocol

### 6.1 The port

`IPaymentProvider` grows from two operations to these. Names are for the
builder to settle; the shape is decided.

| Operation | Purpose |
|---|---|
| `Capabilities` | What the channel can do: hold before capture, partial capture, partial refund, void. Payments checks a command against it and refuses with a stable code instead of calling. |
| Start | Opens a payment. Answers `Authorised`, `Captured`, `Declined` or `ActionRequired`. |
| Capture | Captures an amount against a reference. |
| Void | Releases an authorisation, or cancels a pending payment. |
| Refund | Starts a refund with the caller's refund id as its idempotency key. Answers `Succeeded`, `Accepted` or `Declined`. |
| Get | The provider's current view of a payment and its refunds, for reconciliation. |
| Read notification | Takes the raw body and headers of an inbound request. Authenticates it and returns a neutral notification, or rejects it. |

Two rules shape the port's types, both for section 10:

- They use primitives and the port's own records, with no reference to
  `Payments.Domain`. `AuthorisationRequest` takes `OrderId` from the domain
  today; that dependency is removed.
- Authentication of a notification is the port's job, never the
  endpoint's, so the endpoint does not know which signature scheme a
  channel uses.

### 6.2 Channels

A channel is a named registration of the port: a base address, a
credential, a notification secret and resilience budgets, registered
through the existing `Add<Hop>()` pattern (ADR-055) and resolved by name.
The intent stores its channel name. `Payments:DefaultChannel` names the one
used for a new intent. Options are validated at start (ADR-130); a channel
name is held to a path-segment-safe character set (ADR-212).

### 6.3 The neutral protocol, version 2

`HttpPaymentProvider` implements the port against this protocol. It is the
only adapter in this repository.

- `POST v2/payments`, `POST v2/payments/{reference}/capture`,
  `POST v2/payments/{reference}/void`,
  `POST v2/payments/{reference}/refunds`, `GET v2/payments/{reference}`,
  and a capabilities read. Every write carries an idempotency key and
  amounts in minor units with an ISO currency.
- Notifications are `POST`ed by the provider side to Payments' ingress.
  Each carries a provider event id, the reference, the kind, the amount,
  and a timestamp. It is signed with HMAC-SHA256 over the timestamp and
  the raw body with the channel's secret; Payments refuses a signature
  that does not match and a timestamp outside a five-minute window.
- The protocol is written down once, as an OpenAPI document under
  `docs/`, with the notification schema and the signing rule beside it.
  Version 1 (`v1/authorisations`) is removed in the same release as its
  last caller; nothing outside this repository speaks it.
- Provider text (decline reasons, references) is held to ADR-084's
  character set before it is recorded.

### 6.4 The simulator and the conformance suite

- The simulator has to hold state, call back and sign. Whether static
  WireMock mappings can still do that is for the builder to establish; if
  they cannot, the simulator becomes a small program in `tools/`, built
  into the same Compose unit and image slot as today. Scenarios are
  selected the way the current mappings select them, and cover: approved
  at once, action required then approved, then declined, then never
  answered; one-step capture; a lost notification; a duplicate
  notification; a late approval after cancellation; refund accepted then
  succeeded, and then failed.
- The conformance suite is a test project that takes a base address and a
  secret and exercises the protocol from the outside. It runs against the
  simulator in CI. It is published as a container image so that a
  connector in another repository can be held to the same suite.

## 7. Endpoints

| Route | Caller | Notes |
|---|---|---|
| `POST /v1/payments/notifications/{channel}` | The provider side, in-cluster | Not routed by the gateway. Anonymous at the HTTP layer and authenticated by the channel's signature; reachable only from the peers NetworkPolicy names (the simulator, an adopter's connectors). Body capped at 64 KB, rate limited per channel, raw body handed to the channel's port. Retry-safe as convergent (ADR-058): the provider event id is unique per channel, a repeat answers success without effect. Applies the outcome in one local transaction and answers; no provider call on this path. |
| `GET /v1/payments/{orderId}/action` | The customer who owns the order | A new authenticated gateway route, more specific than the admin catch-all. Subject bound from the principal against Payments' own order record. Returns the kind, the value and the expiry while the intent is `Pending`, and not found otherwise. Responses are not cached. |
| `POST /v1/payments/{orderId}/refunds` | `payments:admin` | Keyed idempotent command; the key is the refund id. |
| `GET /v1/payments/{orderId}` | `payments:admin` | Exists; gains capture and refund rows. |

The client calls the action read through the gateway with its own token;
the BFF is not involved and ADR-051 is untouched. The value of an action
is never written to a log, a trace attribute or a metric label.

A provider that can only call a public address is the in-process case of
section 10, and the public route is added then, not now.

## 8. Persistence and workers

- `PaymentIntent` gains its status set from section 5, the channel, the
  action (kind, value, expiry), and captured amount. The action value is
  cleared when the intent leaves `Pending`.
- `Refund` gains identity, amount, reason, status and the provider's
  reference; the existing void row stays readable.
- A notification log, unique on channel and provider event id, is the
  dedupe record and the audit trail of what the provider said. It holds
  the neutral fields, not the raw body.
- A reconciliation worker runs in a new host, `Payments.Worker`, with its
  own image, chart and canary entry; the autoscaled API never polls a
  provider. On `SwitchedPollingWorker` it claims intents pending longer
  than a configured age and refunds `Requested` longer than theirs, asks
  the provider (or re-issues Start, section 5), and applies the answer
  through the same code path a notification uses. It has pacing options
  (ADR-157) and an operator switch, and is scaled by hand. ADR-063 and
  ADR-104 do not cover it today: the worker's ADR extends the first to
  this chart and places the switch in the second's table.
- Every transition is guarded by the intent's current status under the row
  lock, so the second of two reports of the same outcome changes nothing.
- Erasure is unchanged (ADR-141); the notification log holds no payer.
  Intents and refunds are not purged, as today. The notification log is
  purged by the worker after a configured age, which is a new decision
  and has no rule to follow.

## 9. Messaging

New in `Common.Contracts.Payments.V1`, each with its Appendix E.1.1 row and
recorded-shape test:

| Contract | Kind | Carries |
|---|---|---|
| `PaymentActionRequired` | Event | Order id, action kind, expiry |
| `PaymentCaptured` | Event | Order id, reference, amount, currency |
| `PaymentCaptureFailed` | Event | Order id, reason code |
| `PaymentRefundFailed` | Event | Order id, refund id, reason code |
| `CapturePayment` | Command | Order id, amount, currency |
| `RefundPayment` | Command | Order id, refund id, amount, currency, reason code |

`PaymentRefunded` gains an optional refund id. Payments newly consumes
`ShipmentDispatched` and newly sends `FlagOrderForReview` to Ordering,
with two new review reasons (payment after cancellation, capture failed);
both need their broker grants and their Appendix E rows. The builder
confirms that Ordering handles `FlagOrderForReview` for an order whose
saga instance is gone, and makes it so if it does not.

## 10. Keeping the in-process path cheap

The owner may later move a provider adapter into the Payments process to
save the hop. These four rules, all enforced now, make that a matter of
days per provider and not a rewrite:

1. **The port is the seam, the protocol is one adapter.** Nothing outside
   `HttpPaymentProvider` knows the neutral protocol exists.
2. **The port has no dependency on the service's domain** (section 6.1),
   checked by an architecture test, so its project can be published as a
   package the day it is needed. It is not published now.
3. **Notification authentication sits behind the port** (section 6.1), so
   an in-process adapter verifies its provider's own signature at the same
   ingress route with no endpoint change.
4. **Channels are resolved by name from registrations** (section 6.2), so
   an in-process adapter is one more registration.

What moving would still cost, and is deliberately not built now: packing
the port, a composition point where an adopter's adapter is registered in
the host, the egress policy from the Payments pod to the provider, and a
public gateway route to the notification ingress. An
adopter's connector should keep its translation in a library and its HTTP
surface thin, so that the library is what moves.

## 11. Observability, security, testing

- Metrics per channel: payments started, pending age, notifications
  accepted, rejected and duplicated, reconciliation hits (each one is a
  notification that never arrived), capture and refund outcomes. Alerts
  for a pending-age breach, a run of rejected notifications and a
  reconciliation rate above a threshold, each with a runbook.
  `order-review.md` replaces its manual refund at the provider with the
  refund endpoint.
- The notification ingress: its NetworkPolicy peers and rate limit are
  reviewed as one change. A rejected notification answers without saying
  why. Secrets come from the existing secret path; the notification secret
  is per channel and rotatable with two valid at once.
- Tests follow §12: domain transitions without mocks; handlers against
  real SQL Server and RabbitMQ; the adapter and the ingress against the
  simulator on loopback; the saga's new send on the in-memory harness; the
  journey in `Platform.IntegrationTests` extended with action-required,
  capture and a partial refund. Race tests for notification against
  reconciliation and against cancellation are required, not optional.

## 12. Chapters and decisions that move

New ADRs, each superseding what it replaces and never rewriting it:

- A payment intent may be pending on a customer action, and Start is
  called outside the order's lock. Supersedes ADR-218 and the placement
  ADR-049 decided, for Start only, and the earlier spec's section 4
  rejection.
- Provider notifications enter in-cluster, authenticated by a channel
  signature.
- Payments captures on dispatch and reports a failure itself.
- Refunds are commands with their own identity.
- Providers are named channels behind one port; the neutral protocol is
  versioned and has a conformance suite.
- Payments has a worker host; extends ADR-063 and amends ADR-104's table.

Chapters amended in the PRs that change the code: §3.2 (Payments' row,
what it consumes and accepts), §4.1 (the sixth project), §9.6 (what
Payments does beside the saga), §10 (the endpoints), §11 (the customer's
gateway route), §13 (metrics and alerts), §15 (the new workload),
Appendix E.

## 13. Left to the builder

- The PR sequence. A workable order: port and protocol version 2 with the
  simulator; pending intent and action read; notification ingress; the
  worker host and reconciliation; capture; refunds; conformance image and
  runbooks.
- Names of types, options, metrics and review-reason codes.
- Whether the simulator stays on WireMock (section 6.4).
- Table shapes, indexes and migration order.
- Thresholds: pending age before reconciliation, pacing, rate limits.
