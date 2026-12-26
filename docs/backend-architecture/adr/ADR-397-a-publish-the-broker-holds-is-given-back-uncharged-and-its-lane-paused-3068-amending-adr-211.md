# ADR-397 — A publish the broker holds is given back uncharged and its lane paused (#3068), amending ADR-211

**Decision.** Every send an outbox row makes to the broker, a `Broker` row's
publish and a `Local` handler's own send alike, runs under
`BrokerDeadline.Limit`. A send that meets it throws `BrokerBlockedException`;
the pass then tries no further `Broker` row, and one statement at its end hands
back the rows it claimed and did not deliver, taking off the attempt
[ADR-211](ADR-211-the-outbox-claim-counts-each-attempt-so-a-row-whose-failure-is-never-written-still-reaches-the-attempt-cap-2073.md)'s
claim counted. For `OutboxDispatcher.BrokerPauseSeconds` after such a pass the
timer's passes claim no `Broker` row. The two lanes keep one claim and one pass
([§9.4](../09-messaging.md#94-the-transactional-outbox)).
**Why.** A broker in a memory or disk alarm blocks its publishers: the publish
neither fails nor returns. The pass waits for both its lanes, so one such
publish held every `Local` row, and with them the read models and the cache
invalidations, for as long as the alarm lasted. A deadline alone was not enough:
charged as a failure, it walks each row down the backoff ladder and abandons it
in a little over forty minutes for a fault that was never the row's; and a
backlog of `Broker` rows older than the `Local` ones fills every claim, so the
`Local` rows would still not be reached. A claim or a loop for each lane would
have freed them too, and was refused again for what
[ADR-165](ADR-165-the-outbox-lanes-keep-one-claim-splitting-them-freeing-the-broker-lane-but-not-the-drain-1559-adding-to-adr-164.md)
and
[ADR-168](ADR-168-the-outbox-lanes-keep-one-claim-after-adr-166-as-well-1570-adding-to-adr-165-and-adr-166.md)
measured. A deadline on every `Local` projection was refused because it would
cut a slow one that was working.
**Consequences.** While the broker blocks, a `Local` row waits at most one
deadline in each pause, and each replica finds the block for itself. A broker
that is down with the bus retrying inside the publish meets the deadline as
well, so that outage abandons nothing either; only a publish the broker refuses
is charged. A scheduled send to a broker without the delayed-exchange plugin is
held the same way, so it is handed back uncharged and pauses the `Broker` lane
too. A message whose own publish always outlasts the deadline is therefore never
abandoned: it shows in §13.6's broker-lane alert and in the `Outbox publish
blocked` line, not in the abandoned count. A send given up on may still reach
the broker when it drains: a `Broker` row's duplicate carries the row's
`MessageId` and the inbox absorbs it, while a `Local` handler's is a second
message its receiver has to answer as the first. A `Local` handler that sends
has to go through `BrokerDeadline.SendAsync`, and nothing but review holds a new
one to it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
