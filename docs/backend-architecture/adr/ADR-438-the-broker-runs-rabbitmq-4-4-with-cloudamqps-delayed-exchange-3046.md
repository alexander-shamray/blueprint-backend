# ADR-438 — The broker runs RabbitMQ 4.4 with CloudAMQP's fork of the delayed exchange, and Quartz follows it (#3046), amending ADR-021

**Decision.** `deploy/compose/rabbitmq` builds from RabbitMQ 4.4 and takes the delayed message exchange from
[CloudAMQP's fork](https://github.com/cloudamqp/rabbitmq-delayed-message-exchange), pinned by version and SHA-256 as
[ADR-021](ADR-021-saga-timeouts-are-scheduled-by-the-broker.md) pins it. A broker that holds pending timeouts moves from
4.1 through 4.2, as [`UPGRADE.md`](../../../deploy/compose/rabbitmq/UPGRADE.md) beside its Dockerfile says. When the
plugin no longer fits, saga timeouts move to Quartz with its store in Ordering's own database, the replacement ADR-021
names. It no longer fits when the supported RabbitMQ lines have no build of it, or when the standing number of
undeliverable timeouts costs the broker more than the move does.
**Why.** Community support for RabbitMQ 4.1 ended on 31 January 2026, and for 4.2 on 31 July 2026. The original plugin
is archived, its last build is for 4.2, and it stores messages in Mnesia, which 4.3 removed, so no supported line has a
build of it. The fork was checked before it was taken: it keeps the original's MPL 2.0 licence, a company that hosts
RabbitMQ maintains it, its archives are built by a workflow in the public repository, and they hold no native code. Its
Leveled store, a second archive in the same download, is Apache 2.0. 4.4 was taken over 4.3 because its community
support runs to 31 July 2027 and 4.3's ends on 31 January 2027. Quartz is preferred to the delayed delivery quorum
queues have had since 4.4, where a publisher sets `x-opt-delivery-time` on the message. That is replicated and needs no
plugin, but it was not shown to cancel a message, which is the cost ADR-021 names, it would make every scheduling
endpoint's queue a quorum queue, and MassTransit's delayed scheduler publishes to an `x-delayed-message` exchange and
not to it. Quartz cancels, and leaves the state machine as it is.
**Consequences.** The platform depends on a fork with few maintainers, and each RabbitMQ minor waits for a build of it.
A pending timeout is still one copy on one node: it survives a restart, which a test in `Ordering.Api.Tests` holds, and
not the loss of the node. The fork's own guidance is for delays of a day or two, and an order that ships arms one of
three days. Starting 4.4 on a volume 4.1 wrote loses every pending timeout and logs nothing about it, so the path in
the note is not optional for a broker with orders in flight. A permission pattern in `definitions.json` may be at most
4096 characters on 4.4, and at most 1024 on the 4.2 the upgrade passes through, which `ordering-svc`'s read already
exceeds.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
