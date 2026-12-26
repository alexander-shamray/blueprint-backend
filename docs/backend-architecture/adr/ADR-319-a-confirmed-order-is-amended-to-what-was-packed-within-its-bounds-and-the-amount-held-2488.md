# ADR-319 — A confirmed order is amended to what was packed, within its bounds and the amount held (#2488), amending ADR-315

**Decision.** `Order.Amend` moves the lines an amendment names, each by its
line id, to the quantity packed, while the order is `Confirmed` and at no
other status; a line it does not name keeps its quantity. A quantity is zero
or more, within its unit's places and at most the line's upper bound
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md));
zero takes the line out of the total and leaves it on the order. The new total
is at most `HeldAmount`, and an amendment that leaves every line at zero is
refused as a cancellation. One rule broken refuses the whole amendment. Each
line keeps `OrderedQuantity`, written by its first amendment, so the order
still shows what was asked for, and a null bound or authorisation amount
reads as what was ordered rather than as the quantity or the total, which an
amendment moves; this amends ADR-315. The order keeps every amendment id it
applied and returns at once on one it holds, before reading its status; an
amendment that changes a quantity raises `OrderAmendedDomainEvent` at
`Revision`, one above the last, and one that changes nothing raises nothing.
`Ordering.V2.AmendOrder`, an order id, an amendment id and a line id and
quantity per line, is accepted on `ordering-commands` from whoever packs the
order, never from the saga, and refused as a rule unless the order is
`Confirmed`, but retried while it is still awaiting stock or payment.
`Ordering.V2.OrderAmended` publishes the revision, every line with its
ordered and current quantity, the total and the currency, and no customer;
`OrderPacked` now carries the last revision and each line's ordered quantity.
`ordering.OrderSummaries` keeps the latest revision's total, which neither a
stale revision nor a late placement replaces. Inventory, Payments and the BFF
consume `OrderAmended`, and Notifications `OrderPacked`, in the pull requests
after this one; the messaging gate's `owed.txt` lists each until it lands.
**Why.** A product sold by weight is packed to what the scale says, and
[the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md)
settles the difference before despatch by amending the order rather than by a
second charge (its sections 4.1, 5.5 and 8). The bound and
the amount held are what the customer was told and what Payments holds, so an
amendment inside both needs nobody's consent; one outside either is put to
the customer, which this order cannot yet ask, so it is refused. A line id
rather than a product names the line because a replacement will put one
product on two lines. The command is keyed by its amendment id rather than by
the transport's: a sender that retries mints a new transport id, and a stale
amendment applied after a later one would undo it, which the inbox alone
cannot see. The revision lets each consumer ignore an amendment it has
passed. Amendment needs the packing step on
([ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)):
off, the order is `Packed` once confirmed and every amendment is refused.
**Consequences.** Until the consumers land, an amended order's reservation,
authorisation and buyer's view still hold the placed quantities and total,
the stock a lowered line frees is not released, and a despatch captures the
placed total, which Payments recorded from `OrderPlaced`, until Payments
consumes `OrderAmended`; the packing step stays off by default until then.
The amendment ids grow with each amendment, in a JSON column only the order
reads. A refused amendment tells its sender nothing but the acknowledgement,
since no contract carries the refusal; the sender reads the order. A summary
row an amendment creates before its placement counts the placement at the
amended total.

**Amended by
[ADR-334](ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)**:
an amendment may also put products on the order that the customer did not
order, where they allowed it at checkout.

**Amended by
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)**:
an amendment that takes a line above its bound is put to the customer, and
applied once they accept it.

**Amended by
[ADR-338](ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)**:
`AmendOrder` is accepted on `ordering-picking-commands`.

**Amended by
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)**:
an amendment moves a line's discount with its quantity and leaves the order's
charges as they are, and both are in the total it is judged on.

**Amended by
[ADR-394](ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)**:
a picking service that found nothing of an order ends it with
`CancelUnfilledOrder`, and an amendment to zero is refused as before.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
