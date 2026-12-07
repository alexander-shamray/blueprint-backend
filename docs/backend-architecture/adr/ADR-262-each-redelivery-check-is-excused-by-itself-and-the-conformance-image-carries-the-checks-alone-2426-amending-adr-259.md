# ADR-262 — Each redelivery check is excused by itself, and the conformance image carries the checks alone (#2426), amending ADR-259

**Decision.** Each of the two redelivery checks of
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)
is a rule of `Profile.Rules` in its own right: `refusedRedelivery` for the
notification answered `409` and `unansweredRedelivery` for the one cut off.
A profile excuses either with a reason, in its top-level `excused`, as it
excuses any rule no amount selects; excusing the approval's scenario still
excuses both. The simulator's profile excuses neither. **The image is
published with the property `ConformanceImage`**, which the project's file
reads to leave out the suite's own tests, the in-process simulator and the
packages only they use. The Dockerfile sets it at restore and at publish; no
other build does, so `dotnet test` is the whole project as before.
**Why.** The two checks ask different things of a channel. One that sends
again on a refusal and not on silence, or sooner on one than on the other,
could be excused only by excusing its approval, which sets aside the signed
approval, a rule it keeps. An image another repository pulls and verifies
should hold what it runs: the suite's tests and an engine started only
inside this repository are neither, and each is something a consumer's
scanner reports. A property in one project keeps ADR-259's one suite, where
a second project would give the checks and their tests two places to differ.
**Consequences.** There are two compilations of one project, and only the
image build compiles the second: a check that comes to use something left
out is green in `dotnet test` and red in the image leg. The driver of a
simulator at an address stays in the image, with the provider side it calls.
The simulator in process is one half of a partial class whose other half
calls it, so a run of the image given no address fails with the same refusal
by another path. The entry point still selects the protocol's namespace,
which in the image is all there is to select.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
