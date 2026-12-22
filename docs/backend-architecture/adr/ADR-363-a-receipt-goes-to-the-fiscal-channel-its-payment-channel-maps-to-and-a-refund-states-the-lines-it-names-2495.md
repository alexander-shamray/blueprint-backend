# ADR-363 — A receipt goes to the fiscal channel its payment channel maps to, and a refund states the lines it names (#2495), amending ADR-357 and ADR-361

**Decision.** Receipts keeps the payment channel each capture and refund names,
and the lines a refund names, in `receipts.OrderCaptures`,
`receipts.OrderRefunds` and `receipts.OrderRefundLines`. A refund whose event
names no channel takes its capture's.

**Which fiscal channel.** A deployment may have several. `Fiscal:BaseUrl` and
`Fiscal:ApiKey` are the one called `default`, required as before, and each
further one is a name under `Fiscal:Channels` with an address and a key of its
own. `Fiscal:ByPaymentChannel` maps a payment channel to one of them, and a
payment whose channel is unknown or unmapped goes to the default. Each has its
own HTTP client, so one that is down opens no other's circuit. The seller is the
deployment's, the same on every channel.

A sale's receipt goes where its payments map. The worker writes that name on the
receipt, in `FiscalChannel`, before it asks, and every later try goes there
whatever the map has become. A refund's receipt goes where its sale's went, and
its own payment channel is not looked up.

**What is stated.** Each payment on a receipt carries `channel`, and `means`, a
code `Fiscal:PaymentMeans` gives its channel. A refund of less than the sale
that names lines carries `refundedLines`: each packed line it is for, with the
quantity and the money that go back. A refund of the whole total still states
the whole content, whatever lines it named. Every new member is optional in
[`docs/protocols/receipt-v1.yaml`](../../protocols/receipt-v1.yaml), and
`content` stays null for a refund of less, so version 1 stands.

**Two receipts Receipts refuses itself.** It asks no channel, and the receipt
ends `Refused` with one of `ReceiptRefusals`' reasons:

- a sale whose payments map to different fiscal channels;
- a refund of less than the sale that names a line, or more of one, than was
  packed.

**Why.** An idempotency key is one channel's to remember. If a changed map moved
a receipt between two tries, both channels could issue it, and one sale would
have two fiscal receipts. A refund's receipt names its sale's, and only the
channel that issued that one can find it.

One sale has one receipt
([ADR-354](ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)).
Split between two channels, each would state goods it was not paid for in full,
so a person decides instead.

[ADR-361](ADR-361-a-capture-and-a-refund-name-their-channel-and-a-refund-may-name-its-orders-lines-2495.md)
left a wrong line to be found by the fiscal channel. Receipts holds the packed
lines, so it sees one the order never had. It has no name or price to state for
such a line, and going by amount instead would hide the mistake in a legal
record. It does not add refunds up: two that name the same goods reach the
channel, which judges them.

`content` was not reused for a refund's lines. Its figures add up to the amount,
and a refund's need not, as a charge may go back too. The tax inside a returned
line is left to the channel, which has the category and the rate.

**Where this departs from
[the design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md).**
Its section 6.4 gives the means a default. Here a payment whose channel is not
in the map is sent with `means` null, since a guess would stand on the receipt.
Its section 6.2 puts the lines a refund names before the whole content. Here the
whole comes first, as every line and charge is given back.

**Consequences.** Removing a channel from the configuration strands the receipts
given to it. Each fails until `Fiscal:GiveUpAge`, then becomes a review, and so
does a later refund of a sale issued there. Renaming one does the same, and
renaming a payment channel moves its next sales to the default without a word:
Receipts does not know Payments' names, so it cannot refuse a map that names
none of them.

The migration gives every receipt that exists to `default`, the one channel
there was. The version before writes no `FiscalChannel`, so
`Fiscal:ByPaymentChannel` stays empty until no pod of it is left. A receipt such
a pod asked for during the rollout has to be given to `default` before the map
is stated, and
[the protocols' README](../../protocols/README.md) has the statement.

`receipts.fiscal.duration` does not say which channel answered. The receipt's
row does.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
