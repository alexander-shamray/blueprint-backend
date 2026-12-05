# ADR-226 — A composite host may run every host in one process, each in a container of its own

**Decision.** Every host — each service's `Api` and `Worker`, the BFF and the
gateway — builds through a `Build` method on its own `Program`, and its entry
point is the health probe's line, that call and `Run`. A composite host, a
project of its own beside them, holds one table of the hosts, `HostTable`,
calls the same methods for the rows its `Composite:Run` key names, or for
every row when the key is absent, and runs the results in one process, each
started and ready before the next. Each keeps what `Build` gave it: its own
service container, its own bus and broker account
([ADR-036](ADR-036-the-broker-has-a-per-service-identity.md)), its own
database and login ([ADR-001](ADR-001-database-per-service.md)), its own
listening endpoints and its own configuration: the host's own
`appsettings.json`, then the process's environment and arguments, then the
subtree `Hosts:<name>` laid over both, so a key under no host's name serves
every host and one under a host's name serves that host alone. `HostPlacement`
is how a caller of `Build` supplies the three. Nothing is registered once for
two hosts, and no building block learns that it may have a neighbour. The
composite host stops the process when
any host it runs stops, which is what `BackgroundServiceExceptionBehavior`'s
setting in `AddCommonWebDefaults` already does to one. Migrators are not
hosts and stay the jobs
[§15.2](../15-cicd-deployment.md#152-container-images) builds. The composite
host is an option and never the default, and the switch is which Compose
file is named: Compose's baseline
([§14.1](../14-local-development.md#141-docker-compose--the-baseline)) and the
charts name the hosts one by one as before, the composite host ships as one
image and a Compose file of its own on the ports the baseline publishes, and
it has no chart and no canary descriptor, so
[§15.5](../15-cicd-deployment.md#155-release-strategy) does not release it.
`HostTableTests` holds the table to the solution: a web host the solution
has and the table lacks fails it, naming what to add.
**Why.** [§1.1](../01-purpose.md#11-read-this-first-should-you-build-microservices-at-all)
tells an adopter to default to a modular monolith and says the seams are
already cut, and nothing in the tree showed it: the only form that ran was one
process a host. An adopter with one team and one machine pays for an
orchestrator, an image a host and a network between them to run a platform
whose boundaries would hold without any of it. The other way to one process
was a single container with every shared registration keyed by service, and
it was declined on what the tree shows. `IPipelineBehavior<,>` is an open
generic every service registers, so one container runs each command through
every service's copy; `InboxFilter`, `EfIdempotencyMarkerStore` and
`MigrationRunner` take the non-generic `DbContext`, which one container can
alias to one service only; `AddMassTransit` gives a container one bus, so
either every service shares a broker account and ADR-036 is gone, or each
becomes a marker-typed bus the default form must then declare too; and the key
would be written on handlers in `Application`, in both forms, for a form most
deployments never run. A container a host costs none of that: the default
form's `Program.cs` loses its body to a method and gains nothing at run time.
Adopting a module runtime from outside was declined for the reason
[ADR-013](ADR-013-dapr-not-adopted.md) gives for a sidecar, and because it
would replace the outbox, the inbox and the saga rather than host them.
**Consequences.** The hosts share a process and so a fate: one host's leak,
its runaway loop or its escaped exception takes every other down with it, and
they share one thread pool and one heap that no limit divides. They are
released together, which is
[§2.4](../02-architecture-at-a-glance.md#24-the-consistency-model)'s
distributed-monolith trap chosen on purpose; a deployment that needs either
isolation runs the default form.
Telemetry does not survive unchanged. `AddObservability` subscribes
each host's providers to meters and sources whose names are shared across
services and told apart by `service.name` alone, and a name is process-wide:
in the composite host every provider hears every host's measurements and
spans, so each is exported once a host under the wrong name until the shared
instruments carry the host as a tag or the composite host owns one provider
for all. The dashboards, alerts and SLOs under `deploy/observability/` are
written a workload and are not claimed to hold for this form. The gateway's
`Build` sets the process's default propagator, so in this form every host
propagates trace context as the gateway does and none extracts baggage. The
image is built, signed and published with the others, because the pipeline
gate admits no Dockerfile under `src/` outside the image matrix, though
nothing deploys it. The scaffold does not add a new service's row; the
table's test is what says so. Static state is
shared too — `Dispatcher`'s invoker cache and `ProjectionInvoker`'s, both
keyed by type and so harmless today, and a rule a later static must keep. The
network between hosts is loopback but is still the network: the broker, the
token endpoint and every gRPC hop are as they were, and
[ADR-227](ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md)
is the record that removes the last of those. A second form is a second
surface for every gate to miss: the composite host needs a smoke of its own
that walks an order, or it rots unseen while the default form stays green.

**Amended by
[ADR-230](ADR-230-in-the-composite-host-one-provider-owns-every-span-and-each-meter-no-hosts-factory-made-adding-to-adr-226.md)**:
one provider of the process's own hears every span and each meter no host's
factory made, and the propagator is the process's by `HostPropagator`'s
rule. **Amended by
[ADR-232](ADR-232-the-scaffold-joins-a-rendered-service-to-the-composite-host-and-its-removal-takes-it-out-adding-to-adr-226.md)**:
the scaffold adds a rendered service's row. **Amended by
[ADR-237](ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)**:
the rules, panels and SLO queries under `deploy/observability/` read in
this form what they read in the other, the stress summary excepted. This
record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
