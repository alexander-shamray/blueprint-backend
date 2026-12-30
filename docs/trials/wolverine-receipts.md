# Trial of Wolverine as the transport of Receipts

Report of issue 3049, 30 December 2026. It is the review point
[ADR-436](../backend-architecture/adr/ADR-436-masstransit-stays-on-the-pinned-version-8-until-a-trial-of-wolverine-is-judged-3045-amending-adr-003.md)
names. The code stays on the branch `feat/receipts-on-wolverine-trial` and is not merged. An ADR decides; this only
recommends.

## Recommendation

**Do not move to Wolverine now. Stay on the pinned MassTransit 8.**

- It works. Receipts ran on Wolverine 7.4.3 beside services on MassTransit 8.5.13, and no message was lost.
- It gives us little. Speed is the same within the noise, and our own code for the transport grew from 99 lines to 540.
- Its defaults are unsafe for us. As installed, it can lose a publish without an error, and it drops a message no
  handler takes. We had to write around both.
- The trial moved the easy part. The order saga is the hard one, and it would be a rewrite with a second message store.

If version 8 has to be left in a hurry, price the paid version 9 first: it should need the least change to our code,
though nobody has measured that here. Keep Wolverine as the second choice, and this branch as its starting point.

What would change this advice: Wolverine reading several MassTransit types from one queue by itself, a public way to
read the exchange a delivery came through, and a send that reports its failure.

## Can one queue carry several MassTransit message types?

Not with Wolverine's built-in interoperability, which gives a queue one default type. It can with a mapper of our own
(`Wire.cs`, 68 lines), which reads the type from the message body. So the queues did not have to be split.

## Load, both ways, with a broker restart

2,000 messages went in from a MassTransit neighbour while 2,000 went out through our outbox, over one RabbitMQ. In the
restart runs the broker was down for at least 3 seconds in the middle.

| | MassTransit 8.5.13 | Wolverine 7.4.3 |
|---|---|---|
| In, no restart, median of 5 (range) | 106/s (60 to 130) | 110/s (62 to 184) |
| Out, no restart, median of 5 (range) | 339/s (201 to 361) | 277/s (179 to 498) |
| Restart runs completed | 31 | 62 |
| Messages lost in them | 0 | 0 |
| Events recorded twice by Receipts | 0 | 0 |
| Second copies on the wire, average per restart | 4.9 | 4.7 |
| Restart runs that stalled | 0 | 1 |

- **Speed is a tie.** Other work ran on the machine, and one transport's runs differ threefold among themselves. Both
  took 16 messages at a time.
- **Second copies are normal on both.** After a restart a sender repeats what was not confirmed, under the same message
  id. Our inbox drops it. The neighbour in the test has no inbox, so it saw them.
- **One Wolverine run stalled** after the restart and was stopped after more than two minutes, before its messages were
  counted. The cause is not proven. The likely one is that our send waited for a confirmation with no time limit, since
  Wolverine's sender takes no cancellation token. The send now gives up after 30 seconds and repeats. 27 restarts since
  then had no stall, but the 36 before it had only the one, so this is not proof.
- One MassTransit run is left out. It hung because the test's own broker permissions were lost at the restart, which was
  a fault of the test and is fixed.

## Code size

Lines of code in Receipts' `Messaging` folder, without blank lines and comments.

| | Lines |
|---|---|
| MassTransit | 99 |
| Wolverine | 540 |

About 93 of the shared lines MassTransit uses (the inbox filter, the exchange check, the event consumer) have their
counterpart inside the 540. A second service would share most of the 540, so the cost is mostly paid once.

A design that gave up our own inbox, outbox and queue rules for Wolverine's would be shorter. It would also reopen the
ADRs behind them, and the issue ruled it out.

## What had to be written because of Wolverine

"Seen" means it happened here, in a test or a run. "Source" means it was read in the code of version 7.4.3.

| Finding | Known from |
|---|---|
| A publish the broker refuses returns as if it had been sent, so our outbox would mark the row as done | Seen |
| Publisher confirmations are off, and messages are not saved to disk, unless asked for | Source |
| The public API takes no message id, which our outbox has to set | Source |
| A message with no handler is acknowledged and dropped; MassTransit parks it in `_skipped` | Source |
| A message with no id among the broker's own properties gets a made-up one, which our inbox would record | Source |
| Failed messages move through the default exchange, which our broker permissions refuse | Seen |
| The exchange a delivery came through is on an internal type, so ADR-191's check reads it by reflection | Seen |
| A shared queue `wolverine-dead-letter-queue` is declared by default; our permissions refuse it and start-up hangs | Seen |
| With no broker at start, the host stops or goes on without the transport for good, so we start it ourselves | Source |
| The default mode does not start without a further package that holds a compiler, even where nothing is compiled | Seen |
| The options object cannot be disposed synchronously, which broke tests that did so | Seen |
| A code generator reaches every project above, the migrator included, and had to be removed there | Seen |

The reflection is the weakest point: an update of the library may break it. The check then refuses deliveries and parks
them, so it fails safe but stops the service's work.

## What stayed the same and what changed

Same, checked by tests: queue and exchange names and bindings, broker permissions (`check_permissions.py` passes
unchanged), the `_error` and `_skipped` queues with the headers our tools read, the inbox, the outbox and the in-process
dispatcher.

Changed:

- **Retries** are five as before, at 3, 5, 9, 17 and 33 seconds. MassTransit adds a random spread around the same steps.
- **Metrics** `messaging.masstransit.consume*` are gone, and Wolverine's own have other names. The canary for
  `receipts-api` judges a release by the old ones. `repo_gate`'s check refuses the branch for it, rightly, and four of
  the canary's own tests fail. The queue alerts are not affected.
- **The readiness check** is `wolverine-bus`, not `masstransit-bus`.
- **Fault events** (`Fault<T>`) are no longer published. Receipts' failed messages are still parked.
- **Licences.** The licence gate refuses `WolverineFx.RabbitMQ` until Appendix B clears it. The package says MIT.
- `messaging_gate.py` learnt one more way of binding a consumer, with a test of its own.

The canary, licence and Appendix B work was left undone on purpose: it is owed only if Wolverine is chosen.

## Both libraries in one process

`Platform.Composite` runs every host in one process, and it works with Receipts on Wolverine and the rest on
MassTransit. One test needed to know Wolverine's start-up line.

## What the order saga would need

The saga was not moved. This comes from our code and Wolverine's guide.

| Today | On Wolverine |
|---|---|
| A state machine of 869 lines with 7 states | A class with a method per message; the states become our own field and checks |
| 7 timeouts, held by the broker (ADR-021) | Held in Wolverine's own message tables, or in memory, which a restart loses |
| The saga's outbox is MassTransit's, in the saga's transaction (ADR-032, ADR-112, ADR-174) | Replaced by Wolverine's tables, or by ours with new code |
| The saga's row is locked while a message is handled | A version check, once we map it, and a retry |
| Sagas in progress | Old rows and waiting timeouts need a migration, or both versions run until the old ones end |
| About 5,100 lines of saga tests, most on MassTransit's test harness | Rewritten for the most part |

This is several times the work of Receipts, and it carries the risk: an order's money and stock depend on it. No
estimate in days is given, because the trial did not measure one.

## Changes in test setup

- `Neighbour` is new: a MassTransit bus beside the service, which now publishes the events the endpoint tests send.
- The shared in-memory inbox suite drives MassTransit's filter, so Receipts has its own version on the real broker.
  One of its eight checks, on the test fixture itself, was not carried over; the other services still run it.
- Four tests of MassTransit's harness, telemetry switch and consumer registration went away with what they tested.
- `ArchitectureTests` names three unsigned packages as not ours, as it did Dapper.
- `ConsumerCallRuleTests` puts each Wolverine consumer behind MassTransit's interface, so the shared rule still sees it.
- `TransportTests` and `InteropTests` are new.

## Not checked

- Memory, start-up time and image size.
- A real deployment, Compose included, and a run longer than a few minutes.
- The effect of an update of Wolverine on the code that reads its internals.
