# ADR-436 — MassTransit stays on the pinned version 8 until a trial of Wolverine is judged (#3045), amending ADR-003

**Decision.** Stay on the pinned MassTransit 8 until the trial of Wolverine (#3049) is judged. The review point of
[ADR-003](ADR-003-masstransit-v8-pinned.md) is the trial's report, in place of its date: the ADR that judges the report
chooses among ADR-003's exits. A trial closed with no report is the same review point. If a security problem that this
solution can reach is found in version 8 before then, it is not left for the trial. One in a dependency is answered by
that dependency's pin. One in MassTransit itself is closed by configuration or by our own code, and where neither can,
by our own build of the pinned release from its Apache 2.0 source with that fix alone, and the choice of an exit is made
then rather than at the report.
[ADR-014](ADR-014-wolverine-not-adopted-but-kept-as-the-exit.md) stays in force: a trial is not an adoption, and its
code is not merged.
**Why.** The vendor ends support for version 8 on 31 December 2026 (https://massient.com/). The release we run keeps its
licence and does not stop working that day, so what ends is the supply of fixes, and choosing an exit before its cost is
known would be the larger risk. Wolverine is the likeliest exit (ADR-014) and nobody has measured it here. The other
three are not taken now:
- **Paid version 9** is a recurring charge that an adopter of this reference implementation
  ([ADR-062](ADR-062-the-domain-is-a-reference-implementation.md)) would have to take on too, and paying first would
  settle the question the trial is there to answer. It stays open to whoever judges the report.
- **A transport of our own on `RabbitMQ.Client`** would have us write and maintain what MassTransit gives us: the saga
  state machine, its repository and outbox, retries, redelivery, error queues and topology. That is more code to get
  wrong than the library whose support is ending.
- **A community fork** has no record to judge yet. On 30 December 2026 OpenTransit had published no package, and
  PublicTransit's newest was from July 2025 and older than our pin. Moving to one would change who is trusted for the
  code and bring no fix. One that goes on to release fixes for version 8 may be weighed with the report.

**Consequences.** From 1 January 2027 nobody owes us a fix for version 8, and nobody is bound to say whether a flaw
found in version 9 is in version 8 too. The audit of
[ADR-209](ADR-209-nugets-audit-warns-on-every-restore-and-fails-only-the-scheduled-audit-and-a-change-that-could-move-a-package-2010.md)
hears only an advisory that names our version, so its silence proves less than it did. An advisory with no fixed release
keeps the scheduled audit red, and every change that could move a package with it, until our own build replaces the
package or the advisory is suppressed by name. That build would be ours to publish, sign and keep for as long as it is
used. A broker or .NET release that version 8 does not work with has no answer but an exit. And the review point is now
an event with no date: a trial that is put off puts the decision off with it, and nothing but #3049 being open says so.

**Amended by
[ADR-441](ADR-441-masstransit-stays-on-the-pinned-version-8-after-the-trial-of-wolverine-3049-amending-adr-003-adr-014-and-adr-436.md)**:
the report is judged and no exit is chosen. The answer to a security problem in version 8 stands past the report, and
version 9 comes before Wolverine when the question is opened again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
