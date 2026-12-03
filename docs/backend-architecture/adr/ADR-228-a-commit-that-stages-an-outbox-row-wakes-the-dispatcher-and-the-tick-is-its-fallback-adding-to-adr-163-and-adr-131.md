# ADR-228 — A commit that stages an outbox row wakes the dispatcher, and the tick is its fallback, adding to ADR-163 and ADR-131

**Decision.** [§9.4](../09-messaging.md#94-the-transactional-outbox)'s
`OutboxDispatcher` starts a pass when a transaction that staged an
`OutboxMessage` commits in its own process, rather than at the next
`PollInterval` tick. The commit is seen by an EF Core interceptor in
`Common.Infrastructure`, which `AddOutboxWake` attaches to the service's
context: it notes a staged row when the changes are saved and raises the
signal once the transaction that holds them has committed, or once the save
has, where no transaction was open. A rollback raises nothing, and nor does a
transaction disposed uncommitted, whose note the next transaction on that
context discards. A host that registers the dispatcher without `AddOutboxWake`
does not start. The signal is a
singleton of the host's own container, never a static, and holds one request
however many commits raise it, so the commits a pass overlaps start one pass
after it and not one each. The loop is
[ADR-131](ADR-131-the-switched-polling-loop-is-held-once-in-commoninfrastructureswitchingswitchedpollingworker-1083-adding-to-adr-113.md)'s,
so `SwitchedPollingWorker` gains a wake a worker may supply, waits for the
tick or the wake, whichever comes first, and reads the operator switch before
the pass as before any other. `PollInterval` and the timer stay as they are
and are now the fallback: the tick finds a row another replica staged and
then died on, a row whose backoff has run out, a claim whose lease expired,
and a row a lost signal left behind.
[ADR-163](ADR-163-the-outbox-dispatcher-publishes-broker-rows-side-by-side-and-claims-again-at-once-after-a-full-claim-1535-adding-to-adr-131.md)'s
backoff is kept by one rule added to it: after a pass that claimed rows and
delivered none, or that threw, a wake is not honoured until the next tick. A
pass whose claim came back empty leaves the wake open, because an idle
outbox's every tick is such a pass and closing on it would leave the wake
shut for good. A worker that supplies no wake behaves as it did.
`SwitchedPollingWorkerTests` holds the loop to passing on a wake before the
tick, reading the switch first, honouring a wake after an empty pass,
ignoring one after a stalled or failed pass until the tick, and ending on a
stop; the
interceptor's suite holds it to raising on a commit that staged a row, and to
silence on a rollback and on a commit that staged none; and one service's
test proves the wiring, by a command whose row is delivered with the timer
never ticking.
**Why.** An idle outbox makes every event wait for the tick: a row committed
just after one pass sits until the next, so a delivery starts up to
`PollInterval` late, and half of it on average, whatever the broker and the
consumer then take. That wait is paid again at every step of a chain that
crosses services, and by a `Local` row before a buyer can read what they have
just written. It is also the larger part of an event's latency while the
platform is quiet, which is when a person is most likely to be watching one
order; under load ADR-163 already removed it, because a full claim starts the
next pass at once. The writer and the dispatcher are in one process — the
dispatcher is registered in the `Infrastructure` of each service that stages
rows — so the writer can say what the timer can only discover. Shortening
`PollInterval` was the other way and was declined: it buys latency with a
claim statement a tick on every replica for ever, on tables whose claim
[ADR-167](ADR-167-the-saga-outbox-is-clustered-on-its-inbox-message-index-1570-adding-to-adr-032-and-adr-112.md)
and the records after it show is not free, while a wake costs a claim only
when there is a row to take. A notification from the database was declined as
a second mechanism to operate for a signal the process already has.
**Consequences.** Delivery is no more certain than before and is not claimed
to be: the row is the guarantee, the wake is an optimisation, and nothing may
be written to need it. The wake is heard only where the commit was made, so a
replica that commits and stops before its pass leaves the row to another
replica's tick, as today; and a host that stages rows without running the
dispatcher gains nothing. Claims now follow the commit rate up to one pass at
a time, where an idle or lightly loaded replica made two a second: at a
moderate rate that is more claim statements than before, each short and each
finding work, and whether it moves the outbox's contention is measured by a
rerun of the stress plan and not argued here. No debounce is added until that
run asks for one. A broker that is down is asked about once a tick: the first
pass to fail closes the wake, and the tick that reopens it finds only rows
still backing off. The interceptor is one more
thing on every save. The loop's timer takes the dispatcher's `TimeProvider`,
so that a suite can hold the tick back and see what else starts a pass. A
test that
relied on a row staying undelivered until it drove a pass
([§12.4](../12-test-strategy.md)) must switch the dispatcher off or supply no
wake. [§13.7](../13-observability.md#137-starting-slos)'s `projection.lag`
target is not tightened here; it has more room than it did, and a tighter one
is its own decision once the lag is measured. The saga's sends are not
touched: they leave by
[ADR-032](ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)'s
outbox, which this dispatcher never reads.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
