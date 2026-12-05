# ADR-239 — That a call in process keeps its caller's context out is held by InProcessGrpcTests, amending ADR-237

**Decision.** That the owner of a call answered in process runs in an
execution context its caller's does not flow into
([ADR-227](ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md))
is held by `InProcessGrpcTests`: directly, by the test that leaves a value
in the caller's context for the owner not to find, and through the tests of
the carried token, which fail when the caller's request reaches the owner
by that road. `SpanHostTests` holds the host a span carries and does not
hold this.
**Why.** [ADR-237](ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)
says of that rule that "no test here holds it". Written of `SpanHostTests`
it is true, and it reads as though nothing held the rule at all, which was
not so when it was written and is less so since the direct test. The
stamping of a span's host depends on the rule, so a reader weighing ADR-237
needs to know it is kept.
**Consequences.** The rule is held twice, once by a test that names it and
once by tests that would fail for another reason first, so a change that
breaks it turns several tests red and only one of them says why. ADR-237's
decision is otherwise as it was.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
