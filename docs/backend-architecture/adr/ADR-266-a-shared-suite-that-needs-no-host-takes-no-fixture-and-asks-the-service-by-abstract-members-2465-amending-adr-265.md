# ADR-266 — A shared suite that needs no host takes no fixture and asks the service by abstract members (#2465), amending ADR-265

**Decision.** A shared suite whose facts read no running host takes no
`ServiceFixture`, and its derived classes join no collection. What differs
between services it asks for by abstract or virtual members, which each
service's derived class overrides. `MetricsRegistrationTests`, for
[§13.6](../13-observability.md)'s registration rules, is the first: a service
gives it the collection its registration helpers fill, its
`MetricsInitialiser` and the metrics types it is known to register. The rest of
[ADR-265](ADR-265-a-suite-every-service-runs-alike-is-an-abstract-class-in-commontestsupport-2465-adding-to-adr-056.md)
stands: the class is abstract, in `tests/Common.TestSupport`, and runs only in
the test projects that derive from it.
**Why.** ADR-265 was written for suites over a service's tables. It puts each
one over the shared fixture, and says that a shared class can ask a service
only for what the fixture has. The registration rules are about a
`ServiceCollection` that is never built, and a fixture would start containers
to read it. Seven services each had a copy. Two of the copies, Ordering's and
Privacy's, did not name the service's own metrics type in the fact that checks
what the selector finds.
**Consequences.** A derived class of such a suite is longer than one over the
fixture, because the registration and its configuration are the service's. The
shared class trusts what it is given: a service that leaves a helper out of the
collection hides that helper's metrics types from the suite, as a copy could.
A suite that needs a database, a broker or the host still takes the fixture.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
