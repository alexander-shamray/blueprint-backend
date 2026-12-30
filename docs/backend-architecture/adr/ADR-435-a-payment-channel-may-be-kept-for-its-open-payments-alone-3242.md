# ADR-435 — A payment channel may be kept for its open payments alone, and is then not offered to orders (#3242), amending ADR-251 and ADR-434

**Decision.** A channel may state `Payments:Channels:<name>:Offered` as `false`. No new payment is then opened on it: an
order that names it is declined with `DeclineReasons.ChannelUnknown` as
[ADR-434](ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md) has a name nobody configured declined,
whether the payment is the order's first, an attempt that follows a new price, or a supplement.
`GET /v1/payments/channels` leaves it out. Nothing else about the channel changes: a payment already open on it is
started again, captured, voided, refunded, reconciled and reported on as before. Unset is offered, and the host refuses
to start on a value that is not a boolean, and on a `Payments:DefaultChannel` that is not offered. The chart takes it
as `offered` in an entry of
[ADR-251](ADR-251-the-payments-chart-renders-every-configured-channel-from-paymentproviderchannels-amending-adr-234.md)'s
map and refuses at render what the host refuses.
**Why.** A payment keeps its channel, so a channel being retired stays configured for as long as one may call it, and
ADR-434 offered every configured channel: customers could go on opening payments on it, so there was always another. The
reason stays `channel_unknown` because to an order the two are one case, a name it could not have read in the list, and
a reason of its own would tell a client that a private channel exists. Letting an order already paid through the channel
open its later attempts and supplements there was rejected: such an order can be amended for as long as it lives, so
the channel would have no day it stops taking money. A default that is not offered was rejected because an order that
names no channel would still be opened on it.
**Consequences.** An order placed on the channel just before it is withdrawn is cancelled if its payment was not yet
open, and one repriced after it is cancelled too. An amendment that needs a supplement on it stays unapplied. Moving
the default comes before withdrawing it, or in the same change. A Payments older than this release ignores the setting
and goes on offering the channel, so the setting takes full effect once every instance is on this release. A captured
payment still counts as open, since a refund calls its channel, so a channel that has taken money is kept until the
deployment will refund nothing more on it. No setting says when that is, and `ChannelCoverageCheck` goes on naming a
removed channel at each start for as long as such a payment is on record.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
