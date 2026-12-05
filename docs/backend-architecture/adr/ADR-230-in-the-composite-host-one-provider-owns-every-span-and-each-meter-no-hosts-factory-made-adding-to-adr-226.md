# ADR-230 — In the composite host one provider owns every span and each meter no host's factory made, adding to ADR-226

**Decision.** In the composite host
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md))
telemetry has two owners, and what decides between them is whether the thing
measured belongs to a container or to the process. A host keeps what its own
container made: its log pipeline, and a meter provider that exports only the
instruments of meters its own `IMeterFactory` created, each under the host's
own `service.name` as in a process of its own. The composite host owns the
rest in `ProcessTelemetry`, built once the hosts are: the process's one
tracer provider, and a meter provider for the meters no factory made — the
runtime's, MassTransit's and any other a library holds in a static. Both
subscribe to what each host would have, through the methods
`AddObservability` itself subscribes by
([§13.2](../13-observability.md#132-opentelemetry)), so there is no second
list of names; they export as a host's do, read the composite host's own
configuration, and carry its `service.name`, the assembly's unless
`OTEL_SERVICE_NAME` names another. The composite host does this from
`HostPlacement.Services`, after a host's own registrations: it removes the
host's tracer provider and adds one view to its meter provider. No building
block reads a key for it, and `AddObservability` builds what it built. The
Redis connections a host would have traced
([§8.2](../08-caching-redis.md)) are given to the process's provider instead.
The default propagator is the process's too, and `HostPropagator` takes its
place: it reads a host's request as the default that host's own `Build` left
would, so a service joins its caller's trace and reads its baggage while the
gateway still starts a root trace
([ADR-083](ADR-083-the-edge-starts-a-root-trace-and-a-callers-trace-context-stops-there.md)).
**Why.** ADR-226 recorded the defect and left it: a source's name, and the
name of a meter made outside a container, are the process's, so every host's
provider heard every host's spans and measurements and exported each once a
host under its own name, and each instrumentation ran once a host for one
request or command. Of the two ways out it named,
tagging the shared instruments with the host means an edit to every
instrument in every building block for a form most deployments never run,
and gives a span nothing. One provider for all is the other, and for spans
it is the only one: an `Activity` carries nothing that says which container
started it. A meter does. `Meter.Scope` is the factory that made it, and
every instrument the platform declares is made through its host's factory,
so a view that keeps a host's own scope returns its measurements to it
alone, with the name the dashboards read, and costs no building block a
line. Leaving each host its tracer provider with the exporter removed was
declined: the instrumentations would still run once a host. A key
`AddObservability` reads was declined too, because `AddRedisConnections`
asks for tracing as well, and a third caller would have to know the key.
**Consequences.** A span no longer says which host it came from. Every span
of the process carries the composite host's `service.name`, so a trace is
whole and exported once but a service graph has one node, a trace search by
service finds one service, and the panels, alerts and SLOs under
`deploy/observability/` that select spans or span-derived series by service
do not hold for this form; ADR-226 already declined to claim them. The
runtime's and MassTransit's series are under that one name as well, which
for the runtime is the truth — one heap, one thread pool — and for the
broker's is a loss: consumer and publish rates are no longer split by
service. A log line and a measurement keep their host's name, so the
resource on a log differs from the resource on the span whose trace id it
carries. The split rests on `Meter.Scope`: a meter a host's code makes with
`new Meter` goes to the process and loses the host. It rests as well on the
SDK registering a tracer provider under that one service type, and on the
request instrumentation reading nothing when the default propagator is
`TraceContextPropagator`, which `HostPropagator` repeats for the gateway;
`ProcessTelemetryTests` fails on any of the three. One sampler and one
request filter serve every host, read from the composite host's
configuration, so a host's own `Hosts:<name>` subtree no longer sets its
trace sampling, and it sets the exporter for its logs and its own meters
only. A request going out is written by the SDK's default for every host,
the gateway included, which today writes what the gateway's own did because
the gateway reads no baggage to pass on. The process's provider resolves
each host's Redis connections when the composite host is built, not when
that host starts. Each host still exports its logs and its own meters
itself, so the process holds an exporter a host and one more.

**Amended by
[ADR-237](ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)**:
a span says which host it came from, as an attribute the collector makes its
resource's name, so a search by service holds where it does, and a service
graph for every hop but one answered in process, and nothing under
`deploy/observability/` selects a span by service.
This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
