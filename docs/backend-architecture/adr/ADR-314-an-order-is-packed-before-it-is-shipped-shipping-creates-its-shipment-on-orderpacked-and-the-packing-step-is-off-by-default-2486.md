# ADR-314 — An order is packed before it is shipped, Shipping creates its shipment on OrderPacked, and the packing step is off by default (#2486)

**Decision.** `Order` gains `Packed`, between `Confirmed` and `Shipped`.
`Order.MarkPacked` moves a `Confirmed` order there and raises
`OrderPackedDomainEvent` with the lines and the total; it changes nothing on an
order already `Packed`, `Shipped` or `Delivered`, and refuses any other.
`MarkShipped` expects `Packed`, and a `Packed` order cancels as a `Confirmed`
one does. `Ordering.V2.MarkOrderPacked` is accepted on `ordering-commands` from
whoever packs the order, never from the saga, and `Ordering.V2.OrderPacked`
publishes the order's last revision, zero until an amendment can raise it, its
lines with the quantity ordered and the quantity packed, the total, the currency
and `ErasedUnder`
([ADR-099](ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md)).
`Ordering:Fulfilment:PackingStep`, `OrderFulfilmentOptions.PackingStep`, is off
unless set: off, `ConfirmOrderHandler` packs the order in the unit of work that
confirms it and both events are raised; on, the order waits in `Confirmed` for
the command. A `MarkOrderShipped` that finds an order `Confirmed` packs it
first, since a despatch is Shipping's fact and proves the packing of an order
whose shipment was booked on its confirmation. Shipping creates its shipment
on `OrderPacked`, which it reads on `shipping-packing-events`, a queue no
earlier release reads. In this release its `OrderConfirmed` handler still
creates the shipment too, which `CreateShipmentHandler` finds made either way;
the release after this one's makes that handler create nothing and keeps its
binding. `ordering.OrderSummaries` takes a packing at its confirmation's own
instant, and a despatch at its packing's, as the later of the two.
**Why.** Shipping booked a carrier on confirmation, which left no time in which
an order's content could change before it was despatched and captured. An
explicit step ends that time; despatch closing it would make an amendment race
the capture as the normal case, and a timer cannot know how long picking takes.
Off by default, the reference behaves as it did. The booking's move from
`OrderConfirmed` to `OrderPacked` is a retirement as well as a new binding, and
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)
orders both: a Shipping that stopped booking on confirmation while an Ordering
without `OrderPacked` still ran would book nothing for the orders confirmed
between, and a removed consumer leaves its binding live, so the confirmation's
handler stays and is emptied a release later rather than deleted. The new
queue is that ADR's cross-service answer, so neither track skips `OrderPacked`
while both run.
**Consequences.** Until the second release lands the step holds no booking
back: on, an order waits to be packed while its parcel is already booked, and
no amendment may be built on the step before then. An order confirmed with the
step off reads `Packed` at once, in the summary and on the aggregate, so a
reader that knew `Confirmed` as the last state before despatch sees one more.
Every packed order publishes one event more, and with the step off that is
every confirmed one. The saga takes no part: its despatch timeout still runs
from confirmation
([§9.6](../09-messaging.md)), so an adopter that turns the step on sizes that
timeout to cover packing.

**Amended by
[ADR-338](ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)**:
`MarkOrderPacked` is accepted on `ordering-picking-commands`.

**Note, 2026-12-28.** The summary orders every status by its place in the
lifecycle, these two pairs among them, and no longer by the instants two
replicas' clocks stamp ([§6.6](../06-cqrs.md)).

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
