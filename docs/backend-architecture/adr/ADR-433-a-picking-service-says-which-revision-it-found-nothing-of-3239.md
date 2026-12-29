# ADR-433 — A picking service says which revision of the order it found nothing of, and an order at another is not ended (#3239), amending ADR-394

**Decision.** `CancelUnfilledOrder` takes an optional `Revision`: the highest `OrderAmended.Revision` its sender has
followed, zero where it has followed none. Where a confirmed order is at any other revision, Ordering does not end it
and answers `order.moved_on`, a rule, so the command is acked and not retried. While a proposal waits for the customer
the order is refused for that first, as before, and an order already cancelled answers as
[ADR-394](ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)
says, whatever revision the command names. A command without the member is judged as it was before.
**Why.** ADR-394 takes the sender's word that nothing was found, and that word is about the lines the sender knew.
Staff may put a product on the order while the command is on its way, and the order was then ended with goods on it
that nobody had looked for. The order's revision moves with every amendment and is on every event a sender follows
them by, so it says which lines were meant in one number. The ids of the lines not found were rejected: they would
miss an amendment that raises a line already named. A retry was rejected because a command states the same revision
however often it is delivered. The member is optional because a member added to a contract has to be
([§9.2](../09-messaging.md)), and an account outside the platform may send this command.
**Consequences.** A sender that does not name a revision can still end an order that was given goods since. A refusal is
not published: the sender learns of it by the `OrderAmended` it had not yet consumed, and has to decide again when that
arrives, or the order stays confirmed with nobody working on it. Any revision refuses the command, one that took goods
off, or put a line back at its old location, included, so a sender sometimes decides again to the same end. One that
sends `AmendOrder` and then this command waits for its own `OrderAmended` first. One that began to consume the events
after an order was amended does not know its revision, and leaves the member out for that order. An Ordering older than
this release ignores the member and ends the order.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
