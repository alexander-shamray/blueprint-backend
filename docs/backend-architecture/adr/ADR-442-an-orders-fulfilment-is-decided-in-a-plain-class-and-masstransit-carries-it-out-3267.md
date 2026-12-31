# ADR-442 — An order's fulfilment is decided in a plain class and MassTransit carries it out (#3267), amending ADR-003

**Decision.** What the order saga does about each event is `OrderFulfilmentDecisions`, a class in `Ordering.Application`
that holds no MassTransit type. It takes what the instance holds, one event or one timer that ran out, and the time, and
returns what the instance now holds and the effects to carry out: send a command to a service, arm or disarm a timer,
finish. It reads no clock and does no I/O. Every pair of state and event has an answer: taken, ignored or refused.
`OrderFulfilmentSaga` is the adapter. It correlates, says what a missing instance means, hands every event over in every
state an order can be in, carries out the effects with MassTransit's own scheduling and transition activities, and
throws MassTransit's own exception for a refusal. This amends [ADR-003](ADR-003-masstransit-v8-pinned.md): what
preserves its exits now covers the saga's decisions and not only publication.
**Why.** Version 8 stays, with nobody owing it a fix
([ADR-441](ADR-441-masstransit-stays-on-the-pinned-version-8-after-the-trial-of-wolverine-3049-amending-adr-003-adr-014-and-adr-436.md)),
and every exit but the paid version 9 and a fork would have rewritten the saga, since its rules were written in
`MassTransitStateMachine`'s language. Those rules are the most expensive thing in the service to get wrong, and the
least MassTransit's: which wait compensates and which escalates is the business's. The architecture test that keeps
MassTransit out of the application layer ([§4.2](../04-solution-structure.md)) now keeps it out of them too. A message
bus abstraction of our own was declined, and so was a general saga framework: there is one process, and one class says
it.
**Consequences.** An event now crosses two files, and an effect nobody has needed yet is a new record, a branch in the
adapter and a test for each. The machine no longer shows its own transitions: `NextEvents` names every event in every
state an order can be in, so a test that asks what a state accepts asks the decisions. The instance is copied out of its
row and back on each event. The names of `FulfilmentStage` are what the row stores, so renaming a member strands the
orders in progress. The row, the timers, their tokens, the outbox and the lock are still MassTransit's, so an exit still
has those to replace, and ADR-441's order of the exits stands: its reason that the saga would be a rewrite now holds for
the adapter alone. The queue, the row and every message are unchanged, so releases on either side of this one share
them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
