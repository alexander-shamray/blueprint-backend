# ADR-233 — A commit that leaves a carrier pass a row wakes it, and a pass that claimed is its tick's allowance, adding to ADR-228 and ADR-157

**Decision.** Shipping's two carrier passes
([Appendix E.5.6](../appendix-e-reference-domain.md#e56-the-workers-that-claim-their-own-rows))
each start at a commit that leaves them a row due at once, as
[ADR-228](ADR-228-a-commit-that-stages-an-outbox-row-wakes-the-dispatcher-and-the-tick-is-its-fallback-adding-to-adr-163-and-adr-131.md)'s
dispatcher does, and each keeps its tick as the fallback. `FulfilmentWorker`
is woken by a commit that puts a shipment in `FulfilmentClaims.Claimable`: one
that records a `Pending` shipment, and one that sets `CancellationRequestedAt`
on a `Booked` one, whether it is the cancel consumer's or the worker's own
keep of a booking the carrier would not take back. `TrackingWorker` is woken
by a commit that gives a shipment its first `NextPollAt`, which
`Shipment.Book` stamps with the instant of the booking; no later poll wakes
it, each being `CarrierPacingOptions.TrackingPollInterval` away and so the
tick's to find. Neither backoff raises anything, both being raw SQL that no
interceptor reads. The parts of ADR-228's wake that are not the outbox's move
to `Common.Infrastructure/Switching` as `PassSignal`, `CommitWakeInterceptor`,
`CommitWakeValidator` and `AddCommitWake`; the outbox's types keep their names
and their behaviour over them, and Shipping adds a signal and an interceptor
for each worker, `FulfilmentSignal` with `FulfilmentCommitInterceptor` and
`TrackingSignal` with `TrackingCommitInterceptor`. A worker takes its signal
in its constructor, so a host that registers it without `AddCommitWake` does
not build it, and `CommitWakeValidator` refuses a context that does not carry
the interceptor. Each worker answers `SwitchedPollingWorker.PassStalled` after
any pass that claimed a row, whatever became of the row: a wake is honoured
only after a pass that claimed nothing, so at most one pass that claims runs
between two ticks. The ticks, the batches, the leases and the poll interval
stay as they are. `FulfilmentCommitInterceptorTests` holds the fulfilment
interceptor to raising on those commits and to silence on a rollback, a
tombstone, a void, the worker's own booking and a backoff;
`FulfilmentWakeTests` and `TrackingWakeTests` hold each loop to passing with
the timer never ticking, to leaving the wake open after an empty pass, to
making a second row wait for the tick, and to asking a failing carrier once a
tick however often it is woken.
**Why.** A shipment recorded just after a fulfilment pass waited for the next
`CarrierHop.FulfilmentTick` to be booked, and then for the next
`CarrierHop.TrackingTick` to be polled, though both rows were due the moment
they were committed. In the local stack, whose simulated carrier answers at
once, those two waits were most of the time between an order being placed and
its buyer reading it despatched. The consumer that records the shipment and
the worker that books it are one process, so the writer can say what the timer
could only discover, which is ADR-228's argument and is not repeated here.
What differs is what the tick is for. The dispatcher's tick is only a poll,
and ADR-228 closes the wake after a pass that delivered nothing. These two
ticks are also a rate:
[ADR-157](ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)
has a batch a tick model the carrier's capacity, and a wake honoured after
every booking would let the booking rate follow the order rate instead. So a
pass that claimed has spent its tick, booked or failed, and the wake buys
latency only where the worker was idle, which is when a person is most likely
to be watching one order. That rule contains ADR-228's: a pass that claimed
and failed is a pass that claimed, so a carrier that is down is asked once a
tick as before. A row's own backoff was never the wake's to defeat, because
the claim reads `NextAttemptAt`, `NextPollAt` and the lease whatever started
the pass, and a row not yet due is not claimed. The tracker's wake changes no
cadence: a booked shipment's first poll was already due at the booking, the
tick only found it late, and every poll after it is scheduled as before.
Shortening the two ticks was the other way and was declined, since it raises
the rate the carrier is pressed at for every deployment to shorten a wait that
only an idle worker imposes.
**Consequences.** Against a real carrier the first poll learns nothing whether
it is made at the booking or a tick later, since no parcel is scanned in
either time, so the tracker's wake pays against the simulator and in a walk a
person watches, and is kept because it costs no call the tick would not have
made. A wake's batch can fall just before a tick's own, so over any run of
ticks the carrier may meet one batch more than the ticks alone allowed, and
never more. An order confirmed within a tick of one a wake booked waits for
the tick, as every order did. The claim compares a due time the host's clock
stamped with the database's clock, so where the host's runs ahead by more than
the commit takes, the woken pass finds the row not yet due and the tick takes
it: the wake is lost and the row is not. That is no rare fault: the engine's
container was seen a few milliseconds behind the host that ran the suites,
which is about what a commit takes, so now and then a wake is lost there, and
`FulfilmentWakeTests` and `TrackingWakeTests` commit rows stamped behind the
engine's clock to hold the loop and not the race. The wake is heard only where
the commit was made, as ADR-228's is, so a replica that commits and stops
leaves the row to another's tick. The two passes share one lease column, so a
row both may take goes to the first claim and the other's woken pass finds
nothing. The Shipping context now carries three such interceptors on every
save. `PassStalled` keeps the name ADR-228 gave it and is answered here with
more than a stall, which its two overrides say. A suite that needs a pending
shipment to stay unbooked must leave the worker unstarted, which
[§12.4](../12-test-strategy.md)'s fixture already does for both. Notifications'
`SendWorker` and `PushSendWorker` are paced by ADR-157 too and are not
touched: whether a notice should leave at its intake's commit is its own
decision. Nothing is written to need the wake: a shipment that reaches one of
[ADR-054](ADR-054-a-shipment-stops-waiting-on-its-carrier-at-an-age.md)'s
ages has no commit behind it, and the tick is what finds it.
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
"slower by a tick" now holds only of a shipment recorded while the pass has
this tick's claim behind it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
