# ADR-437 — A despatch of a cancelled order is a review (#3041), amending ADR-401

**Decision.** `MarkOrderShipped` for an order that is `Cancelled` raises a `cancelled_after_confirmation` review and
succeeds. The handler writes the row itself, in the command's transaction, and leaves the order as it is. An order has
one row for the reason, so a live saga that asks for the same review adds none. A shipped or a delivered order still
refuses the command, and one not yet confirmed still has it retried. This amends
[ADR-401](ADR-401-a-despatch-that-finds-no-saga-still-ships-its-order-3004.md), which had a cancelled order refuse it.
An `OrderConfirmed` that finds no saga instance is still discarded ([§9.6](../09-messaging.md)).
**Why.** A customer may cancel after the parcel left and before Ordering has heard of it. The saga then compensates, and
[§9.4](../09-messaging.md) orders nothing between its `OrderConfirmed` and its `StockReleased`. With the confirmation
first it raised the review; with the release first its instance was gone, and the refused command was only counted. The
order knows it is cancelled whatever its saga heard, so it answers for both. The command has to succeed, because a
failure rolls the transaction back and the row with it ([§6.3](../06-cqrs.md)). Faulting on an `OrderConfirmed` with no
instance was declined: a confirmation also arrives late after a despatch or a timeout has ended the saga, and each of
those would page for nothing. Faulting the despatch was declined because the saga cannot see the order's status.
Keeping the instance until the confirmation arrives was declined, since for an order never confirmed none does.
**Consequences.** Where the confirmation was late and no parcel has left, no review is raised, while the other order of
events still raises one: a cancelled order whose despatch is stopped in time needs nobody. The review then comes with
the despatch, too late to stop it, and the work is a return. A despatch of a cancelled order no longer counts as a
domain rejection. A despatch published again under a new id, after a person closed the review and deleted its row,
raises it again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
