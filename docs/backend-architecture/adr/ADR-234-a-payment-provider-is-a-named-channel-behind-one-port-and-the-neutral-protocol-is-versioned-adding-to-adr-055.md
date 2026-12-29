# ADR-234 — A payment provider is a named channel behind one port, and the neutral protocol is versioned, adding to ADR-055

**Decision.** Payments reaches a provider through `IPaymentProvider`, whose
operations are capabilities, start, capture, void, refund, get and read
notification, and whose types carry primitives and the port's own records
with no reference to `Payments.Domain`. A provider is a **channel**: a named
registration of that port with its own address, credential, notification
secret and resilience pipeline, registered by `AddPaymentChannels` under
[ADR-055](ADR-055-an-outbound-hop-registers-beside-its-layer-and-the-host-calls-it.md)'s
pattern and resolved by name through `IPaymentChannels`. A new intent is
opened on `Payments:DefaultChannel` and keeps the channel's name; every
later call for that payment goes to the channel it names, and a name no
longer configured is a terminal fault, never answered by another channel.
The one adapter in this repository, `HttpPaymentProvider`, speaks the
neutral payment protocol, version 2, which
[`docs/protocols/payment-provider-v2.yaml`](../../protocols/payment-provider-v2.yaml)
owns; [`docs/protocols/README.md`](../../protocols/README.md) owns the
signing rule for notifications and the rules for changing a version or an
idempotency key. Authenticating a notification is the port's work, so no
endpoint knows a channel's signature scheme.
**Why.** The port had two operations and one unnamed registration, which
fits a provider that answers every payment at once and is the only one a
deployment has. A provider that needs the customer to act, charges in one
step, or reports by calling back fits neither, and an adopter with two
providers had nowhere to put the second. Naming the channel on the intent
is what lets the default move without stranding payments already open. A
written protocol, served by a simulator and by an adopter's connector
alike, keeps a real provider's format out of this repository
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md),
[ADR-062](ADR-062-the-domain-is-a-reference-implementation.md))
and keeps the port the seam an in-process adapter could later be written
against.
**Consequences.** `AuthorisationRequest`, which
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
and
[ADR-218](ADR-218-a-provider-call-inside-the-lock-is-bounded-against-the-connection-pool-2211-amending-adr-049.md)
cite, is `StartRequest`, and `AddPaymentProvider`, which ADR-055 and
[ADR-070](ADR-070-payments-calls-its-provider-inside-its-consumers.md)
cite, is `AddPaymentChannels`; their rules stand under the new names.
`PaymentProvider:*` is no longer read and a host that still carries it
refuses to start, naming `Payments:Channels:<name>:*`. Version 1 of the
protocol is gone with its only caller. The key that opens a payment changed
from `authorise:{OrderId}` to `start:{OrderId}`, so the release that
carries this is made by the protocols README's rule for changing a key.
Until the intent can wait on a customer, a channel that answers a start
with an action is voided and recorded as declined with
`DeclineReasons.ActionUnsupported`. Until a captured payment can be
refunded on cancellation, one that takes the money in one step is refunded
in full at once and recorded as declined with
`DeclineReasons.OneStepUnsupported`, and a refund the provider refuses or
only accepts is a fault for a person, never a decline. Neither happens on
the reference's channel. The Helm chart still renders one channel, named
`default`, from the
`paymentProvider` values; a deployment with a second sets its keys in its
own overlay. Capture, get and read notification are served by the adapter
and called by nothing yet, and refund by that one path alone; the channel's
notification secret, return address, description and locale are read and
optional, and get their rows in Appendix E and `docs/secrets.md` with the
notification ingress. A payment opened before this decision names the
channel `default`, so the provider that was `PaymentProvider:*` is
configured under that name, or its open payments cannot be voided. The
retry policy does not retry `UnknownPaymentChannelException`.
`ProviderKillSwitch` is still one per endpoint and counts every channel's
faults, so one channel's outage stops the endpoint's work for the others
although their circuits are separate.

**Amended by
[ADR-251](ADR-251-the-payments-chart-renders-every-configured-channel-from-paymentproviderchannels-amending-adr-234.md)**:
the chart renders every channel of `paymentProvider.channels`, and the flat
keys render `default` for one release.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
the protocol gains an optional read by a start's key, behind a capability a
channel may leave unstated, and the port gains `FindAsync`.

**Amended by
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)**:
"Capture, get and read notification are served by the adapter and called by
nothing yet" above no longer holds of capture, which `CapturePaymentHandler`
calls on a despatch and for `CapturePayment`; and refund is called on a
further path, a cancellation that finds the money captured. A captured
payment can now be refunded on cancellation, and the one-step refund this
record makes "until" then is unchanged all the same.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"a refund the provider refuses or only accepts is a fault for a person, never a
decline" above still holds of the fault, and the refund is now also a row: one
refused is `Failed` and raises a `refund_failed` review, and one only accepted
is settled later, when the intent is recorded as declined with
`DeclineReasons.OneStepUnsupported` after all. For an intent already
cancelled the fault still rolls the unit back and no row is written. Refund
is called on one path more, for `RefundPayment`.

**Amended by
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)**:
the protocol has its conformance suite, `tests/Payments.Conformance.Tests`,
which asks a channel each rule of the document from the outside and is
published as the image `payments-conformance`. This record is otherwise
unchanged.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
the capture is called by `TakeCaptureHandler`, whose command
`CapturePaymentCommand` dispatches, and not by `CapturePaymentHandler`.

**Amended by
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)**:
a channel need not have a provider. One of the kind `on-delivery` has a
notification secret and no address, credential or pipeline, and its adapter,
`OnDeliveryProvider`, is the second in this repository and speaks the
protocol's notification alone. A start has a fifth answer, that the payment is
due on delivery.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
the one-step refund this record makes "until a captured payment can be refunded
on cancellation" is no longer made for a payment that is still wanted: a start
answered `captured` is recorded as authorised and captured. One for a payment
already cancelled is refunded as before.

**Amended by
[ADR-434](ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md)**:
"A new intent is opened on `Payments:DefaultChannel`" above holds of an order
that names no channel. One that names a channel is opened on that one, or
declined where it is not configured.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
