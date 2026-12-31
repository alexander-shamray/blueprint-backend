# ADR-441 — MassTransit stays on the pinned version 8 after the trial of Wolverine (#3049), amending ADR-003, ADR-014 and ADR-436

**Decision.** Stay on the pinned MassTransit 8 and do not move to Wolverine. This judges the report of the trial that
[ADR-436](ADR-436-masstransit-stays-on-the-pinned-version-8-until-a-trial-of-wolverine-is-judged-3045-amending-adr-003.md)
waited for, and accepts its recommendation. The report is
[`docs/trials/wolverine-receipts.md`](https://github.com/alexander-shamray/blueprint-backend/blob/4ed2e45a6dab7bdd669f575d61080938d972a08e/docs/trials/wolverine-receipts.md)
on the branch `feat/receipts-on-wolverine-trial`; the trial's code stays on that branch and is never merged.

The question is opened again by either of these, and by no date:
- **A flaw in MassTransit itself that nobody fixes for us**: a security problem this solution can reach, or a defect
  that loses, repeats or corrupts what it carries, which neither configuration nor our own code closes. ADR-436's
  answer to a security problem outlives the report it was written to wait for: our own build of the pinned release with
  that fix alone is what we run while the exit is chosen.
- **A release we have to take and version 8 does not work with**, of .NET, RabbitMQ or a package beside it.

When it is opened, the exits of [ADR-003](ADR-003-masstransit-v8-pinned.md) are taken in this order:
1. **MassTransit 9 is priced first**: its licence at that day's terms, for this solution and for an adopter of it, and
   the change to our code, which nobody has measured.
2. **Wolverine is second**, where that price is declined. The trial's branch is where it starts, and the order saga is
   tried before any service is moved.

A transport of our own and a community fork stay behind both, for ADR-436's reasons.
**Why.** The trial ran Receipts on Wolverine beside services on MassTransit, and Wolverine works: over 62 broker
restarts no message was lost and none was recorded twice. What it does not do is pay for the move:
- **It is more code of ours.** Receipts' `Messaging` folder grew from 99 lines of code to 540, blank lines and comments
  left out. Part of that is a mapper, because Wolverine by itself reads one MassTransit type from a queue and our queues
  carry several.
- **Its defaults are unsafe here.** A publish the broker refuses returns as if it had been sent, and a message with no
  handler is acknowledged and dropped. Both had to be written around, and on Wolverine the check of
  [ADR-191](ADR-191-a-consumer-takes-a-delivery-only-through-its-types-exchange-or-its-endpoints-own-1684-amending-adr-036.md)
  has to read an internal type by reflection, which an update of the library may break.
- **The order saga would be a rewrite**, with Wolverine's message tables beside ours, and an order's money and stock
  depend on it.

Version 9 comes first because it should need the least change to our code, the saga above all. That is an expectation
and not a measurement, which is why it is priced before it is chosen.

The report is evidence for staying and would be thin evidence for moving. It tried one service without a saga, for
minutes at a time, on a busy machine, so its finding that the two are equally fast is not relied on. One further
Wolverine run stalled after a restart, and the cause is not proven. What it says of the saga was read and not tried.
**Consequences.** What ADR-436 says of a version nobody supports is now the standing state and not a wait for a report.
With #3049 closed no open issue stands for the question, so something has to raise it. The audit of
[ADR-209](ADR-209-nugets-audit-warns-on-every-restore-and-fails-only-the-scheduled-audit-and-a-change-that-could-move-a-package-2010.md)
raises an advisory that names our version, and the suites raise a bump that version 8 fails under. Nothing raises a flaw
that is announced for version 9 alone and is in version 8 too. Pricing version 9 only when it is needed means asking
under pressure, at terms that may be worse than today's. The trial's branch falls behind `main` from now on, so it is a
starting point that has to be brought up to date first, and the full report is lost if the branch is deleted: what this
decision rests on is therefore stated here.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
