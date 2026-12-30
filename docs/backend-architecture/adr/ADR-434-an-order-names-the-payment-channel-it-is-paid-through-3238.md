# ADR-434 — An order names the payment channel it is paid through, and Payments refuses one it does not have (#3238), amending ADR-234, ADR-251 and ADR-271

**Decision.** `PlaceOrderCommand` takes an optional `PaymentChannel`, which `OrderPlaced` carries and Ordering does not
keep. Payments keeps the name on its record of the order and opens every payment of that order on it: the first, each
attempt that follows a new price, and each supplement. An order that names none is opened on `Payments:DefaultChannel`,
read at each opening. A name Payments does not have configured is a decline: the intent is recorded as declined with
`DeclineReasons.ChannelUnknown` and no provider is called. It is published as any decline is: a first payment's cancels
the order, and a supplement's leaves the amendment unapplied. Names are compared exactly, case included. Ordering
refuses a name that has not a channel name's shape, as a 400, and judges nothing else of it.
`GET /v1/payments/channels` tells any signed-in caller which channels there are: each one's name, whether it is the
default and whether it is paid on delivery. The edge serves it as `payments-channels`.
**Why.** A deployment with two channels had no use for the second but to move the default to it, so it could not offer a
card and payment on delivery side by side. The choice is the customer's and is made at checkout, and the order's own
event is the one message that reaches Payments for every order before anything is charged. A member on
`AuthorisePayment` was rejected: the saga would have to keep the name and repeat it for each attempt and supplement,
and Payments would trust the sender for what it can record once. Ordering asking Payments at checkout was rejected:
placing an order would then fail with Payments, for a mistake a client that reads the list does not make. Falling back
to the default was rejected, because it charges a customer in a way they did not choose. A fault was rejected, because
no redelivery finds a channel nobody configured.
**Consequences.** A customer whose client sends a wrong name has an order that is placed and then cancelled, and not a
refusal at checkout. The same happens to orders in flight when a deployment removes a channel: a payment already open
keeps its channel under
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
and one not yet opened is declined. Every configured channel is offered: one kept only until its open payments end can
still be chosen, since no setting says otherwise. No amount, address or role limits which channel an order may name.
The list carries names and no text to show: a client words each channel itself. An order does not show the channel it
asked for, since Ordering does not keep it. A Payments older than this release ignores the member and uses the
default, so a client offers the choice once Payments is wholly on this release.

**Amended by
[ADR-435](ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)**:
"Every configured channel is offered" above no longer holds. A channel may be configured and not offered: the list
leaves it out, and an order that names it is declined as one naming a channel nobody configured is.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
