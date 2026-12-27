# ADR-354 — Receipts is a service of its own, and a sale receipt is due once a packed order's total is taken (#2495), amending ADR-271

**Decision.** `src/Services/Receipts/` is an eighth service. It keeps its own
copy of an order and one row for every fiscal receipt the order owes, each in
`Pending` until something issues it. It consumes four events and publishes
none: `OrderPacked` for what was sold, `PaymentCaptured` and `PaymentRefunded`
for the money, and `OrderCancelled`. It reads no amendment, because
`OrderPacked` carries the content as it stands once no amendment can follow
([ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md),
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)).

Nothing orders the four, so each is kept whenever it arrives and the question
of what is due is asked again after it, in the same unit of work
(`OrderRecord`). An order has at most one **sale receipt**. It falls due when
the order is packed and not cancelled, its total is above zero, at least one
payment was captured, every capture is in the order's currency, and one of
these holds:

- What was captured is the total. A refund that arrived first gets a receipt of
  its own, as it would have had it arrived later.
- What was captured less what was refunded of it is the total. Those refunds
  are inside the sale and get no receipt of their own.

After that, **each refund** of a captured payment has a receipt of its own,
keyed by the refund's id, or by its order's where the message carries none
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
A hold released without a capture counts for nothing, on either side.

Nothing is due in any other case, and no row says so. The service keeps no
customer id, address or contact, opens neither Redis connection, and has no
HTTP endpoint of its own yet.

**Why.** A receipt is a legal record made from Ordering's lines and Payments'
money, sent to a third party neither of them talks to. Inside Payments a fiscal
operator's outage would sit beside the platform's strictest change discipline,
and the order's lines would have to follow it there. Inside Notifications it
would be a message, which it is not.
[The design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md)
(its section 4.3) weighs the three.

The packing and the capture come from two services, and
[§9.4](../09-messaging.md) orders nothing between two deliveries. A rule that
waited for one of them by name would lose the receipt whenever the other came
last. The rule in the
design, and in
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)'s
Decision, is the second of the two above alone. Taken literally it makes the
result depend on delivery: a refund of five, overtaking the packing of an order
paid in full, leaves less than the total, and the sale would never have a
receipt. The first of the two closes that, and amends ADR-271 there.

The record is read under a lock on its key, or on the key's absence, because
two of an order's events can both be its first. The unique index on the order
and the refund, which carries no filter, holds one sale receipt per order
whatever the code does.

**Consequences.** A row waits in `Pending` and nobody is told. The receipt
protocol, the worker that speaks it, the two events it publishes, the
customer's read and the alerts are #2495's later parts, and until the first of
them lands the service writes down what it owes and pays none of it. It is in
Compose and in the composite host, and the chart
[§15.3](../15-cicd-deployment.md) asks of every service is owed with those
parts, so no environment runs it. A deployment that gives it one starts its
record at that day: the events of earlier orders are gone from the broker, and
nothing replays them.

Money that is short of the total, or above it with no refund to explain it,
makes no receipt due, and nor does a payment in another currency. Where it was
collected on delivery, a person has the order already
([ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md)),
though not the missing receipt. Where a `CapturePayment` took only a part
([ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)),
nobody is told anything. Nor are they of an order that had an amendment's
refund, and after it a goodwill one, before its packing reached this service:
neither sum is the total, and the event does not say which refund was which.
After a goodwill refund, an amendment returns only what is still kept above the
new total, so the two together leave the total and that sale is due.

A capture and a cancellation that cross are taken in the order they arrive. If
the sale receipt fell due first, the refund that follows gets one of its own
and the two cancel out; if the cancellation came first, neither is due. Both
are correct accounts of money that went back.

The rows name an order, a payment's reference and a refund, so they are
personal data through the order alone. They have no window yet. Retention has
no default to give it, since how long a receipt is kept is a jurisdiction's to
say
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)),
and the setting comes with the receipts it is about.

**Amended by [ADR-357](ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)**:
the protocol, the worker that speaks it and its two events exist, so a receipt
leaves `Pending` as `Issued`, `Refused` or `Abandoned`, and an order whose
receipt failed is flagged for review.

**Amended by [ADR-366](ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)**:
`receipts.Orders` holds the order's customer, so this service holds a customer
id after all, erases it when asked, and has an endpoint, the customer's read.

**Amended by [ADR-399](ADR-399-a-capture-says-how-much-of-it-goes-back-at-once-and-a-sale-receipt-waits-for-it-3074-amending-adr-354.md)**:
a capture says how much of it goes back at once, and the sale receipt waits for
that refund.

**Amended by [ADR-411](ADR-411-a-packing-names-the-supplements-paid-for-its-order-and-a-sale-receipt-waits-for-each-capture-3114.md)**:
the packing names the supplements paid for the order, and no sale receipt is due
before the capture of each.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
