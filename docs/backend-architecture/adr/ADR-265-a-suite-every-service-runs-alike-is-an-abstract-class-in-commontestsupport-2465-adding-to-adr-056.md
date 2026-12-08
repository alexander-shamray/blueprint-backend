# ADR-265 — A suite every service runs alike is an abstract class in Common.TestSupport (#2465), adding to ADR-056

**Decision.** A suite whose facts are the same in every service is one
abstract class in `tests/Common.TestSupport`, over
[ADR-056](ADR-056-a-services-fixture-derives-from-one-shared-body-under-tests.md)'s
shared `ServiceFixture`. Each service's test project derives a sealed class
from it, with its own factory, entry point and context, in its own collection.
`InboxFilterTests`, for [§9.5](../09-messaging.md)'s filter, is the first. A
fact only one service holds stays in that service's derived class. The library
is still not a test project ([§4.1](../04-solution-structure.md)): it takes no
runner, an abstract class is never run, and a service's own
`<Service>.TestSupport` still holds no `[Fact]`.
**Why.** Seven services each had a copy of that suite, and four of the seven
differed in names alone. The rest had drifted: one waited and failed in another
way, and Ordering alone checked that a dropped duplicate is counted, although
the counter is the building block's. The facts still run per service and not
once beside the filter, because each runs over the table that service's own
migrator made, and because one of them asks whether the service's
`DbContext` registration is the instance the filter gets. A fixture can be
shared without a `[Fact]` in the library, which is why
[§12.1](../12-test-strategy.md) allowed none; a suite cannot.
**Consequences.** A change to a shared suite is one edit and reaches every
service, and so does a mistake in it. A service without the derived class runs
none of the facts and nothing reports it, as nothing reported a missing copy
before; the scaffold renders the class. A failure is reported under the
service's class name and a line in the shared file. The shared class can ask a
service only for what the shared fixture has, so a service that needs more
changes the fixture or keeps the fact itself. `Common.TestSupport` references
the assertion library, and `Directory.Build.props` exempts it from CA1707 by
name, as it does the test projects ([§12.2](../12-test-strategy.md)).

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
