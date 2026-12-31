# ADR-450 — A load run is an engine and a journey, and a removal takes the journey (#3032), amending ADR-448

**Decision.** The SLO run and the stress run are two files each. The engine, `slo.js` or `stress.js`, is the same on any
platform: the token, the thresholds or the staircase, and the reading of Prometheus. `journey.js` beside it is what the
platform's own users do, with the rows of [§13.7](../13-observability.md) that traffic can produce. The first line of a
journey names the services it needs, as a shared suite's does, and so does each file only it uses.
[`tools/remove-service`](../../../tools/remove-service/README.md) takes those files out with any of the services, and
writes the text of `no-journey.js` where the journey was. That text gives the engine every name it takes and refuses the
run in `setup()`. A service whose series a run only reads takes its reading out and nothing more. The observability
gate's check 12 holds both files to the engine and to the tree: each name the engine takes is exported, each path asked
for is one the gateway routes, each series read is published, and each service named is a project.
This is the part of the empty platform that
[ADR-448](ADR-448-a-removed-service-takes-the-alerts-only-it-could-raise-3032-amending-adr-447.md) set aside for the
load runs.
**Why.** Both runs place orders, so with the shop gone neither has anything to drive, while most of each is worth
keeping: the token, the verdict, the staircase and the judge know no service. Deleting the runs was rejected because
[§13.7](../13-observability.md) and [§15.1](../15-cicd-deployment.md) name the SLO run as the gate after a deployment,
the stress run is what finds the knee, and an adopter would have to write both again. A run left to drive nothing was
rejected because it would pass. A new journey over what an empty platform still serves was rejected too: that is the
gateway and a BFF whose reads need the services, so its figures would say nothing about the platform the adopter builds.
**Consequences.** An adopter has no load gate until they write a journey, and the run says so by failing and never by
passing. A rendered service gets no journey either, since only its author knows what its users do. Check 12 reads the
shapes the two journeys use, a path written out and a query behind `query:` or `instantQuery(`, and refuses a query it
cannot read; a path put together from parts would escape it. It does not run k6, so a journey that is wrong in another
way shows only when it is run. Removing Payments takes the SLO run's journey and leaves the stress run's, whose orders
then wait in the saga, because that run asserts nothing about them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
