# ADR-380 — A handler's decisions may be tested over a hand-written fake of its service's own port (#2928)

**Decision.** In a service's suites, a test of what a handler, or a worker's
pass, decides may construct it over hand-written fakes of its ports over the
service's database: a repository, a store or a reader, and the unit of work and
the dispatcher it is handed. Such a test asserts the result returned, the state
the aggregate is left in, the events it raised, and which port was asked and
with what. It asserts nothing of the port's implementation: a query, a mapping,
a lock, a concurrency token, a unique index and a transaction are asserted only
over the real database, as
[ADR-010](ADR-010-testcontainers-not-in-memory-providers.md) has it. The fake is
a class under `tests/` and never a mocking library's. The building blocks' own
suites are not in this rule's scope: they take the doubles
[§12.1](../12-test-strategy.md) gives them.
**Why.** [§12.7](../12-test-strategy.md) said to mock only what one does not
own, and most services' suites had long done otherwise, Ordering's among them.
The harm the rule names is a test that proves its double and is read as proving
the database. A branch that turns on an aggregate's state, a clock or an option
has no database in it, and a container buys its test seconds of start-up and no
fidelity. Moving those tests onto the fixture was the alternative, and it was
rejected: it would slow every branch and prove nothing more about it.
**Consequences.** A fake can be wrong about its port, and a handler tested only
over one can be green while the statement beneath it fails. So a fake adds to
the tests over the fixture and replaces none of them: a port still needs its
real implementation driven by a suite with a container. Nothing checks that, nor
the line between a decision and an implementation; a reviewer holds both. A port
that gains a member breaks the build of every fake of it, which is the price of
writing them by hand.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
