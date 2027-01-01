<!-- Removed with: Ordering -->
# Amend and pack an order

A picking service that keeps its own tasks tells Ordering what it packed, with
no claim and no person behind it. It needs Ordering to run with the packing step
on, `Ordering__Fulfilment__PackingStep=true`; off, an order is packed as it is
confirmed and every amendment is refused.

1. **Give it its account**, steps 1 to 3 of
   [the accounts' page](README.md#give-a-service-outside-the-platform-its-account),
   with the part that amends and packs orders and the part that consumes each of these events it needs, all in
   `Common.Contracts.Ordering` and, but for `OrderCancelled`, in version 2:

   | Event | What it tells the service |
   |---|---|
   | `OrderConfirmed` | An order to pick, with the id of each line |
   | `OrderCancelled` | An order to stop picking |
   | `OrderAmended` | An amendment was applied; or a line you moved is back at its old `LocationId`, since Inventory could not hold it at the new one ([ADR-381](../../../docs/backend-architecture/adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)) |
   | `OrderAmendmentProposed`, then `OrderAmendmentAccepted` or `OrderAmendmentClosed` | The customer is being asked about an amendment, and how that ended. Until it ends, Ordering refuses another amendment and the packing. An acceptance with a `SupplementSequence` ends nothing yet: the `OrderAmended` naming that sequence does, or an `OrderAmendmentClosed` ([ADR-379](../../../docs/backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)) |
   | `OrderPacked` | The order is packed and Shipping takes it on |

2. **Deploy it after Ordering**, at a release whose Ordering declares
   `ordering-picking-commands`. Before that queue exists, a command sent to it
   is lost.

3. **Send to `exchange:ordering-picking-commands`**: `AmendOrder` where what was
   packed differs from the order, under an `AmendmentId` of your own that a
   retry repeats, and `MarkOrderPacked` once the content is final. Where nothing
   of the order was found, send `CancelUnfilledOrder` instead, since an
   amendment that leaves every line at zero is refused; `OrderCancelled` with
   the reason `out_of_stock` is its answer
   ([ADR-394](../../../docs/backend-architecture/adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)).
   Put in its `Revision` the highest `OrderAmended.Revision` you consumed for the
   order, or zero where none came: an order amended since is then not ended, and
   you decide again once that `OrderAmended` reaches you. Leave it out for an
   order that may have been amended before you began to consume the event, whose
   revision you cannot know; the order is then ended whatever was added to it
   ([ADR-433](../../../docs/backend-architecture/adr/ADR-433-a-picking-service-says-which-revision-it-found-nothing-of-3239.md)).
   A line you take from another location is its `LineQuantity` with that
   `LocationId`; if it comes back, offer a replacement. A `queue:`
   address is refused, since it binds Ordering's queue, and so is every other
   queue of Ordering's. Any other message sent there is parked unread.

Nothing answers a command, and a refused one is only logged and counted by
Ordering. Take the events above as the answer, and treat their absence as a
refusal to look into.

The account may amend, pack and end any order, one a packer holds in the packing
workspace included. Where you run both, divide the orders between them
([ADR-330](../../../docs/backend-architecture/adr/ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)).
