# ADR-003 — MassTransit v8, pinned

**Decision.** Use MassTransit 8.x (Apache 2.0) and pin the major version.
**Why.** MassTransit v9 moved to a commercial licence in 2026 at $400–1,200 per
month. v8 remains Apache 2.0 and maintained into 2026, and its abstraction over
RabbitMQ keeps the broker replaceable.
**Consequences.** A migration decision is required when v8 maintenance ends.
Options: pay for v9, move to Wolverine, adopt a community fork, or use
`RabbitMQ.Client` directly. What preserves all four is that **no Application or
Domain code touches a MassTransit type**: publication goes through
`IIntegrationEventPublisher` ([§9.3](../09-messaging.md)) and the only MassTransit surface is the
outbox dispatcher, the consumer classes and the bus configuration — all in
Infrastructure. Note that `IPublishEndpoint` and `IBus` are MassTransit types
and so are *not* the abstraction; using them as the seam would mean abstracting
MassTransit behind MassTransit.
**Review by.** Q4 2026.

**Amended by
[ADR-436](ADR-436-masstransit-stays-on-the-pinned-version-8-until-a-trial-of-wolverine-is-judged-3045-amending-adr-003.md)**:
the review point is the report of a trial of Wolverine, in place of the date above, or earlier where a security problem
in version 8 brings it forward.

**Amended by
[ADR-441](ADR-441-masstransit-stays-on-the-pinned-version-8-after-the-trial-of-wolverine-3049-amending-adr-003-adr-014-and-adr-436.md)**:
the trial's report is judged and version 8 stays. The review point is now either of the two events that record names,
and the exits have an order: version 9 is priced first and Wolverine is second.

**Amended by
[ADR-442](ADR-442-an-orders-fulfilment-is-decided-in-a-plain-class-and-masstransit-carries-it-out-3267.md)**:
what preserves the exits is also that the order saga's decisions hold no MassTransit type, so an exit rewrites the
adapter that carries them out and not what they decide.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
