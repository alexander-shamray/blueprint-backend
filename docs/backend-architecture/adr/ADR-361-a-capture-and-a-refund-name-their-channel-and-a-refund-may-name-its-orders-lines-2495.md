# ADR-361 — A capture and a refund name their payment channel, and a refund may name the order lines it is for (#2495), amending ADR-258 and ADR-357

**Decision.** `PaymentCaptured` and `PaymentRefunded` carry `Channel`, the name
the deployment gives the payment channel the money came by
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)).
It is read from the payment's intent when the event is raised, a void's
included, and the refund's own row does not keep it.

`RefundPayment`, and the operator's `POST /v1/payments/{orderId}/refunds`, take
optional `Lines`: which of the order's lines the money is for, each by its id
with the quantity and the amount that go back. Payments keeps them with the
refund, in `payments.RefundLines`, and `PaymentRefunded` carries them when the
refund succeeds, at once or later. The payment read lists them. A refund that
names none is by amount, and so is every refund Payments makes of its own
accord: a cancellation's, a one-step return, a late payment's and an
amendment's.

Payments holds no order's lines, so it does not check that a line exists, was
packed or cost that much. It refuses only what no order could have, by one rule
for both wires (`RefundPaymentRules.AreLines`): more lines than an order holds,
one with no id or named twice, a figure its column or its currency cannot state,
no quantity, an amount below nothing, or lines that together come to more than
the refund. Less is admitted, since a refund may give back a charge as well.

The lines are part of what the refund's id names. The same id with other lines,
or with none where it had some, is refused as `payment.refund.id_in_use`, as
`RefundPaymentHandler` already refuses it with another amount; only the same
refund asked again changes nothing
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).

**Why.** A refund's receipt states the goods it gives back for, and a
jurisdiction may ask how a payment was made. Only the sender of a refund knows
the first, and only Payments the second. Until now no event said either, which
is why
[ADR-357](ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)
sends a refund of less than the whole by amount and has one fiscal channel for a
deployment.

Whether the lines are right is Ordering's to know, and Payments asking it would
put a call to another service inside a refund. The receipt's fiscal channel
judges what it is given, and a refusal there already reaches a person.

A repeat with other lines could have been taken as a replay, as one with another
reason is. A reason is read by a person and decides nothing; the lines end up in
a legal record, and a sender told of success would believe the second set stood.

**Consequences.** Nothing reads the new members yet. Receipts keeps neither, so
its receipts are what they were, and its use of them is #2495's, with a
migration of its own. Every member is optional, and a message of the version
before has none; such a payment's channel cannot be told from the event
afterwards.

A sender names lines only once every replica of Payments is this version. The
version before ignores them: it makes the refund by amount, and the same refund
sent again with its lines is then refused.

A wrong line is found late, by the fiscal channel or by nobody, after the money
has gone back. Its refund cannot be asked for again with the right ones.

The channel's name is now on the broker, so renaming one changes what consumers
see, on top of what
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
says of a payment opened under the old name.

**Amended by
[ADR-363](ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)**:
Receipts reads both members, and refuses the receipt of a refund of less than
the sale that names a line its order was not packed with.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
