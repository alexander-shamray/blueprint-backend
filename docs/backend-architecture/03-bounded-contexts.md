# 3. Bounded contexts and service decomposition

## 3.1 The context map

A bounded context is a boundary within which a term has one unambiguous
meaning. The same word can name a rich marketing object, with descriptions,
images and categories, in one context and a SKU and a number in another.
These are not the same concept and must not share a class.

The context map is a graph of contexts, each with its type, and the messages
that pass between them. The reference domain's is in [E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map), with the
one-word example worked through.

**Every collaboration the saga has with another service is a round trip, and
the return leg is an event.**
Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Ordering sends a command and
then waits — it does not call and block. The return edges drawn in the map are
what the fulfilment saga ([§9.6](09-messaging.md)) transitions on, and drawing only the
outbound half would depict the request/response topology ADR-002 and ADR-017
exist to reject. The saga has a fourth round trip the map does not draw, because
both of its ends are Ordering: `ConfirmOrder` out to the aggregate and
`OrderConfirmed` back. A held price adds more of the same kind: `CheckHeldPrices`,
`RepriceOrder` and `ExpirePriceWait` out, and the order's answer to each back. Each is
asynchronous on exactly these terms, and the Consumes cell in [E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table) is where it is recorded.

Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), ADR-052's reads are of another
kind, and the map leaves them undrawn because it draws messages: a Shipping
worker reads a delivery address from Ordering over gRPC, and a Notifications
worker reads a mailbox from Keycloak's admin API, each off every request path
([ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)). Each is the departure [§2.3](02-architecture-at-a-glance.md)'s callout records, not a round
trip whose return leg is an event.

Each context is typed core, supporting or generic, and the reason it is a
separate service is recorded beside its type in [E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)'s table for the
reference domain.

Each anti-corruption layer holds the strings its third party supplies to a
character set before it records one, and the tracking number, which a customer
reads, to an alphabet no mail client can make a link of
([ADR-084](adr/ADR-084-a-third-partys-answer-is-held-to-a-character-set-before-it-is-recorded.md)).

## 3.2 Service responsibilities

Each service is described by what it owns, what it publishes, and what it
listens to. The table is the contract summary for the whole platform.

Events are published to anyone interested; commands are sent to exactly one
owner (§9.6). The table's columns are separated because that distinction
determines whether a message uses `Publish` or `Send`, and getting it wrong
means a second subscriber silently executing your business commands.

In the reference domain
([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)),
the table has a row for each service and one for the BFF.

Every cell enumerates. "All customer-relevant events" would be shorter and is
not a contract: it cannot be versioned, reviewed, or checked against what
publishers actually emit. Concretely, in the reference domain ([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)),
Notifications is the clearest case: it publishes nothing, so its row is the
whole of its contract, and the delivery plan builds it last for that reason
([Appendix C.1](appendix-c-delivery-plan.md#c1-service-build-order)) — every name in it belongs to a service that has to exist
first. A subscription list that grows silently is how a consumer ends up bound
to a type nobody meant to give it.

**The table closes in both directions, and the second one is easier to lose.**
Every name in a Consumes cell appears in exactly one Publishes cell — an event
nobody emits is a consumer waiting for ever. Less obviously, every name in a
Publishes cell appears in at least one Consumes cell: a published event with no
reader is a contract the platform is committed to versioning and nobody is
asking for, and it looks identical to the case where its consumer was
forgotten. Concretely, in the reference domain ([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)), `PaymentRefunded`
was that row until Notifications claimed it. Both directions are two set
comparisons over that table, automated precisely because neither failure
produces a symptom: the [messaging gate](../../.github/messaging-gate/README.md) makes them, and holds every row to
what its host's code publishes, consumes and accepts, bar a name the gate's
`owed.txt` lists as owed: stated in the table and not built yet, and an event
its `outside.txt` lists as consumed by an adopter's service and no row
([ADR-276](adr/ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)).
The row of a service that `tools/remove-service` took out is held to no code while the gate's `removed.txt` lists it
([ADR-452](adr/ADR-452-the-messaging-gate-excuses-the-row-of-a-removed-service-3032-amending-adr-447.md)).

Concretely, in the reference domain ([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)), every command
Ordering's `OrderFulfilmentSaga` sends lands on the queue of the service that
owns the decision; the column also holds commands others send, such as
`MarkOrderPacked`, `AmendOrder` and `CancelUnfilledOrder`, which a picking
service sends, as
[E.5](appendix-e-reference-domain.md#e5-9-messaging-and-the-sagas) says
([ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md),
[ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md),
[ADR-394](adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)).
`CancelOrder` and `ConfirmOrder` route back to Ordering itself — the saga
coordinates, the aggregate decides (§9.6).

**Ordering subscribes to its own events, and every entry is the saga rather than
a duplication.** Concretely, in the reference domain ([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)),
`OrderPlaced` starts the workflow. `OrderCancelled`
stops it, and it is in that cell because the saga does not send every
cancellation: [§11.4](11-identity-authorization.md)'s customer endpoint and a
picking service's `CancelUnfilledOrder` cancel the aggregate directly, which the
saga can only learn about by subscribing to the fact the aggregate publishes.
Its absence here was the same gap as its absence from the state machine — a
workflow that went on reserving stock and authorising payment for an order the
customer had cancelled (§9.6).

**`OrderConfirmed` is in the cell for a different reason from those two, and the
difference is worth having.** It is not a second origin: it is the
**acknowledgement of a command the saga itself sent**. `ConfirmOrder` goes to
the aggregate, and the aggregate's own event is the only evidence it
committed — so without this subscription the saga could only assume, which is
exactly what it used to do. A state named for a command's intent rather than
for its effect is what that assumption looked like in the machine
([#126](https://github.com/alexander-shamray/blueprint-backend/issues/126));
`AwaitingConfirmation` and that cell entry are one change.
`OrderPriceHoldExtended` and `OrderPricesMoved` are there for the same reason, as
the aggregate's answers to the saga's `CheckHeldPrices`, and `OrderPriceProposed`
and `OrderRepriced` as its answers to `RepriceOrder`.

**A round trip whose two ends are the same service is still a round trip.**
Concretely, in the reference domain, the
context map ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)) draws no Ordering self-edge, which is a simplification
rather than a claim: the collaboration is real, it is asynchronous like every
one drawn here, and it obeys the same rule that the return leg is an event.

**Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Payments subscribes to
`OrderPlaced` to build its own record of the order — the payer, the total, the
amount to authorise and the currency.** The payer is the one it cannot do
without, and [ADR-028](adr/ADR-028-a-money-movement-command-carries-no-subject.md)
forbids `AuthorisePayment` from carrying one: the subject of a money-movement
decision is the deciding service's to derive, not the sender's to state, and a
subject on that command would transport an authority the receiver already holds.
The subject reaches Payments through the event instead, where it was bound from
a real principal at Ordering's endpoint (§11.4), and the command's arrival is
what makes it look the payer up.

**The other fields are not incidental, which is why the record is of the
order rather than of the payer.** `OrderPlaced` carries `TotalAmount`,
`AuthorisationAmount` and `Currency` — §9.6's saga reads them off it — and
holding them is what lets Payments, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
*disagree* with the `AuthorisePayment` it is handed rather than merely obey it.
The amount it is checked against is the authorisation amount, each line at its
upper bound beside the charges, and not the total: a line weighed after checkout
may cost more than it was ordered at
([ADR-315](adr/ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md),
[ADR-339](adr/ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)).
A channel that holds and captures part of a hold is asked for that amount, and
any other for the total. `OrderAmended` replaces the total at its revision, so
despatch captures what was packed, or the whole hold with the rest refunded
where the channel takes no part, and one after the capture refunds what the
capture still keeps above it
([ADR-322](adr/ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)).
A despatch that finds the payment already captured returns that excess too, so
a capture the provider reported after its own unit faulted is put right by the
redelivery
([ADR-403](adr/ADR-403-a-despatch-returns-what-an-amended-orders-capture-kept-above-its-total-3005.md)).
Each of these refunds is saved by the unit that decides it, and its provider is
asked once that unit has committed
([ADR-406](adr/ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)),
and so is the refund that ends a captured payment, on a cancellation or a closed
proposal
([ADR-407](adr/ADR-407-the-refund-that-ends-a-payment-is-saved-before-its-provider-is-asked-3129.md)).

**That record also settles why the subject is omitted and the other two are
not, and it is not because only they can be checked.** Once the payer is in
the record, a supplied `CustomerId` would be just as checkable — so
checkability separates none of the three. The line ADR-028 draws is
**instruction versus authority**: the amount and the currency are what to do,
the sender decides them, and a mismatch is a consistency check; the subject is
on whose behalf, and a transported authority is a second source for a decision
that must have exactly one.

**The platform already does this twice, and the closer of the two is the price
projection.** Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
[§6.4](06-cqrs.md)'s `PlaceOrder` reads
`ordering.ProductPrices` — a local projection of Catalog's price events, and
`IProductPriceReader` is documented as *never a remote call* — so a command
handler that needs another service's fact looks it up in a table Ordering owns.
That is exactly Payments' shape: a **write-path** lookup, on the path that
decides, against a record built from events.
[ADR-027](adr/ADR-027-the-order-summary-stores-product-ids-and-resolves-the-name-locally.md)
is the same mechanism on the read path, for product **names** rather than
prices — the two tables are deliberately distinct, and `ordering.ProductPrices`
has never carried a name.

What differs is what the local copy buys. There, a synchronous hop avoided;
here, an assertion nobody could verify replaced by a record the service owns.

> **The subscription is a precondition, not a decoration, and the ordering
> between the two messages is not guaranteed.** §9.4 orders nothing between two
> deliveries, so, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), an
> `AuthorisePayment` can arrive at Payments before the
> `OrderPlaced` it would be resolved against — the same race the
> `ReleaseStock` bullet below records, one service over. **A missing
> record is a wait, not a decline.** Payments must not publish
> `PaymentDeclined`, which is a business verdict about a payer it has not yet
> identified.
>
> **What it must not do either is rely on the ordinary retry envelope, and an
> earlier version of this callout did.** §9.8's command policy is five
> exponential in-memory retries capped at a minute; a reorder outlasting that
> reaches the error queue [§13.6](13-observability.md) pages on, turning a
> routine race into an operational fault in about a minute. **A wait needs a
> mechanism that lasts as long as the wait.** Concretely, in the reference
> domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Payments' command endpoint therefore needs **delayed
> redelivery** — ADR-021's delayed exchange is already on this broker — with a
> window reaching §9.6's fifteen-minute payment timeout, so an order whose
> `OrderPlaced` never arrives compensates on that timeout rather than paging
> long before it. An order whose price is held waits longer than that once its
> hold is extended, and then pages first.

**A cancellation can reach Payments ahead of the `AuthorisePayment` it
follows, too**, and in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)) Payments records it
rather than racing it: the authorisation that arrives after it is declined with
a reason Payments owns and charges nothing, and `PaymentRefunded` is published
only when an authorisation is voided or money is returned. That decline is a
verdict on the order, not on a payer, so the rule in the callout above still
holds where Payments has no record of the order at all — [ADR-049](adr/ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md).

**A payment its provider cannot settle without the customer is a wait, and
not a verdict either.** In the reference domain
([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
Payments keeps it pending with what the customer has to do, publishes no
verdict, only that the payment waits, and lets the order's own customer read
that action; a cancellation that finds it pending ends it at the provider and
is answered with the same decline —
[ADR-235](adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md),
[ADR-248](adr/ADR-248-a-payment-that-waits-on-its-customer-is-published-and-the-buyers-order-detail-carries-what-it-asks.md).

**A payment collected on delivery is a verdict at once, and holds nothing.** In
the reference domain
([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
Payments lets the order go ahead with the event an authorisation publishes,
marked so that no reader shows an amount as held, and records the money when
the channel reports it collected. A refusal or a shortfall at the door is a
review for a person, and moves no order; a shortfall is of the order's total
as amended, or of the payment's share of it where the order has several, up to
the amount the payment was opened for, which an amendment passes only with a
supplement of its own —
[ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md),
[ADR-372](adr/ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md),
[ADR-271](adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md),
[ADR-323](adr/ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md),
[ADR-326](adr/ADR-326-a-payment-on-delivery-is-never-due-above-the-amount-it-was-opened-for-2695.md).

**A cell names a message; it does not say what the message means when there is
nothing to do.** `ReleaseStock` is where that gap was load-bearing, and it is
now closed here rather than assumed in the saga that sends it. Concretely, in
the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Inventory owes two guarantees, both recorded in
[ADR-024](adr/ADR-024-a-release-answers-for-the-order-not-for-the-reservation.md):

- **A `ReleaseStock` always publishes `StockReleased`**, including for a
  reservation that was never held or has already been released. The event
  reports the postcondition — no stock is held for this order — rather than a
  state change, so the sender gets an answer whatever the prior state was.
- **A `ReleaseStock` for an order whose `ReserveStock` has not arrived is
  remembered**, and the `ReserveStock` that follows is refused — answering with
  `StockReleased`, the same postcondition, rather than with
  `StockReservationFailed`, which means an out-of-stock decision and requires
  `UnavailableProductIds` a refusal of this kind does not have.
  [§9.4](09-messaging.md) orders nothing between two deliveries,
  so in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)) a cancellation can reach Inventory
  before the reservation it undoes; without this the reserve creates a hold for
  an order that is already cancelled and nobody is left waiting to notice.

**What remembers it is the order's reservation row, and the row is never
reaped.** Every row, tombstone or not, is the answer a repeated message for
that order gets, and no chapter bounds an order's life, so none bounds the
row's
([ADR-048](adr/ADR-048-a-reservation-row-is-kept-for-as-long-as-its-order.md)).

**A pair of cells does not state a derivation either, and that is the same gap
one message over.** Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
`OrderCancelled` sits in Inventory's Consumes column and
`StockReleased` in its Publishes column, and every reader has been joining the
two by hand. The join is now written down, because [§9.6](09-messaging.md)
stands every absorption of an early `StockReleased` on it, and one of those
absorptions is the only thing between a cancelled confirmed order and a fault:

- **Consuming `OrderCancelled` releases the stock and publishes
  `StockReleased`**, on the same terms as a `ReleaseStock` — the same
  postcondition, published whether or not a reservation was held. So one
  cancellation has **two** independent routes to the event, and §9.4 orders
  nothing between them.
- **Consuming `ShipmentDispatched` fulfils the reservation and publishes
  nothing.** At a location the platform counts, each line's quantity leaves
  what the location has committed, and on hand there falls by as much
  ([ADR-318](adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md));
  at one another system counts neither moves until an import brings figures
  that count the sale
  ([ADR-332](adr/ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)).
  Either way the available level stays where the reserve put it and no
  `StockLevelChanged` is owed; a later release for that order publishes
  `StockReleased` on the terms above and returns nothing to the level,
  because the stock has left.
- **Consuming `OrderAmended` moves a held reservation to what was packed
  and publishes `StockLevelChanged` for each product it moves.** A decrease
  is returned to its location, and an increase takes what the location has
  free; what it cannot take is recorded as a shortfall rather than refused,
  because the goods are already packed
  ([ADR-320](adr/ADR-320-a-held-reservation-follows-an-amended-orders-revisions-and-an-increase-the-ledger-cannot-cover-is-kept-as-a-shortfall-2488.md)).
  A reservation not held, or a revision it has already passed, moves
  nothing, and neither does a line whose sale an import has settled
  ([ADR-332](adr/ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)),
  unless it holds nothing and its product is put back from another location
  ([ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)).
- **A held line the amendment names at another location is given back and taken
  there whole, or stays where it is held, and then `StockMoveFailed` says
  so.** The goods may be in nobody's hands yet, so a move is refused where an
  increase is not, and the order takes the line back to where it is held. A line
  a shortfall left nothing of is taken as an increase
  ([ADR-381](adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)).

> **The second producer is what the saga's absorption is for**, and citing this
> section for it was a mis-citation until this bullet existed. Concretely, in
> the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Payments' `OrderCancelled` → void is argued
> in prose in §9.6 for the same reason: a table can say which messages cross a
> boundary and cannot say that one causes another. Where such a derivation
> becomes load-bearing — and a pager path is as load-bearing as it gets — it
> belongs in a sentence rather than in the reader's head.

> **Decision — in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Inventory keeps
> `OrderCancelled`, and the second route is held deliberately rather than
> tolerated.** See
> [ADR-029](adr/ADR-029-inventory-releases-on-the-cancellation-not-on-the-sagas-word.md).
> Routing every release through `ReleaseStock` would tidy that cell and pay for
> it with a cancellation that releases nothing whenever no saga instance
> survives to send the command — §9.6 finalises down several branches before
> any despatch, and the reservation would then be held until a person noticed.
> The direct route is also the only evidence a cancellation gives the saga: an
> early `StockReleased` proves one reached Inventory, so the states that absorb
> it **record** that on the instance rather than discarding it, and guard their
> forward transitions on what they recorded.
>
> **The absence beside it is deliberate too.** Concretely, in the reference
> domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)), Inventory has no `OrderConfirmed` subscription, so it
> cannot decline a release for an order it has seen confirmed, and a reservation
> already being picked is released like any other — §9.6 raises
> `cancelled_after_confirmation` and [`order-review.md`](../runbooks/order-review.md) has an operator
> reinstate it by hand. Closing that properly means adding a name to that row,
> which is Inventory's decision to take against a real picking process rather
> than that table's to anticipate.

> **Both guarantees exist because the saga's only alternative to an answer is a
> pager.** [§9.6](09-messaging.md)'s `Compensating` settles its stock half
> either on `StockReleased` or on a ten-minute timeout that raises a
> `stock_not_released` review for a human — the state itself leaves only once
> the payment half has settled too, which is a different question and does not
> change what the stock half costs. `StockReservationFailed` reaches
> that state having proved no reservation was ever taken, so under the other
> reading the *routine* path escalates, naming stranded stock that does not
> exist. This is a rule about a service nobody has written, which is exactly
> when it is cheapest to write down.

Note the shapes this produces. Concretely, in the reference domain ([E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)),
**Shipping** and **Notifications** expose no public API at all. Shipping is
reached only through the broker, and [ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md) settles the one read that
would otherwise have asked Shipping for one. Notifications has one caller
besides the broker, the BFF, which registers a signed-in buyer's device over
gRPC on a port no gateway route reaches ([ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)). Having no
public API is not publishing nothing, though: the table in [E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table) gives
Shipping two events to publish, and ADR-051's projection — the BFF's row, a
host's rather than a service's — is built on them.
**Notifications** is the
simplest possible service and the last one the delivery plan builds, and those
two facts are not in tension. It contains almost no domain logic, which is what
makes it cheap; it also publishes nothing and subscribes only to events other
services own
([E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table)),
which is what makes it impossible to exercise before they exist
([Appendix C.1](appendix-c-delivery-plan.md#c1-service-build-order)). Simple to write is not the same as ready to build.

## 3.3 Rules for creating a new service

Require **all four** before splitting:

1. It owns data no other service needs transactional access to.
2. It has a genuinely different scaling, availability or compliance profile.
3. A team can own it end-to-end.
4. Its interface can be expressed as events plus a small query API.

If only some hold, make it a module inside an existing service. Merging two
services later is straightforward; splitting one that shares a database is not.

## 3.4 What does not become a service

- **Shared business rules.** They belong in whichever context owns the decision.
- **A "common" or "core" service.** Everything depending on one service is a
  single point of failure with a coordination bottleneck attached.
- **An entity.** "UserService, OrderService, ProductService" is a database
  schema drawn as boxes, not a decomposition. Split by capability.
- **A database access layer.** If it has no behaviour, it is not a service.

---

[← §2 At a glance](02-architecture-at-a-glance.md) · [Index](README.md) · [§4 Solution structure →](04-solution-structure.md)
