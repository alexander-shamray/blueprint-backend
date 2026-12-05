# ADR-237 — In the composite host a span carries the host whose work started it, adding to ADR-230

**Decision.** In the composite host
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md))
each span of the process's one provider
([ADR-230](ADR-230-in-the-composite-host-one-provider-owns-every-span-and-each-meter-no-hosts-factory-made-adding-to-adr-226.md))
carries the host whose work started it, as a span attribute under
`SpanHost.Attribute`: the key of the resource attribute `service.name`, with
the value that host's own log and meter providers export as theirs, which
`ObservabilityExtensions.ServiceName` gives from the host's own
configuration. The host is read from the execution context and not from the
span. `SpanHost` holds the name of the host a context works for, and a
processor on the process's provider writes it on a span as the span starts.
A host's work enters a context in three places, and the composite host sets
the name at each: around the host's `StartAsync` and `StopAsync`, whose
context its hosted services, its bus and the tasks and timers they start
inherit; first in its request pipeline, by a startup filter added from
`HostPlacement.Services`, which also stamps the server's span, started before
any middleware runs; and where `InProcessMethod` begins the owner's answer to
a call in process
([ADR-227](ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md)),
in the context that call already gives the owner alone. A Redis command's
span is the one kind none of the three reaches, being started when the
instrumentation drains its profiling session on a thread of its own, so
`ProcessTelemetry` hands each host's connections to the instrumentation under
that host's name and the span is stamped by the connection the command went
out on. A span started where no host's context reaches is left without the
attribute and stays the process's: the composite host's own readiness probe,
and a caller outside the hosts. [§14.1](../14-local-development.md)'s
collector then moves the attribute to the span's resource, so what leaves it
names the host as a process of its own would. No building block changes, and
a host in a process of its own carries nothing new. The process's meters take
no dimension for the host.
**Why.** ADR-230 made a trace whole and exported once, and left it unable to
say which host did what: every span under one name, where the other form has
one a host. The span itself cannot say. The hosts share their sources, and an
`Activity` carries nothing of the container that started it, which is why
ADR-230 took the provider from the hosts in the first place. Reading the
host from the service provider in reach was declined, because only some
spans have one in reach — a request has its `RequestServices`, a consumer its
scope, a query and an outgoing call nothing — so it is a rule an
instrumentation and none for the two commonest kinds. The execution context
is what every span's start has, and the runtime carries it through an
`await`, a task and a timer by its own rule, so a name set where work enters
follows that work without any of it knowing. It also fails in the safe
direction. A context can hold another host's name only where one host's code
runs another's in process, which is ADR-227's call and nowhere else, and
that call already runs the owner in a context of its own; everywhere else a
flow that is lost leaves the span unstamped, not wrong. A consumer needs no
entry of its own: the bus's receive loops are started under the host's
`StartAsync`, and `SpanHostTests` fails if a later version starts them
elsewhere. A consume filter registered for it was declined, since it would
run after the receive span had started and would be a second door to the
same context. The key is `service.name` because the thing stamped is the
thing that key names: the name the host's logs and its own meters carry in
this form and everything of it carries in the other. A key of this form's
own would give a trace query two spellings for one fact, and with the same
key a collector's `groupbyattrs` rehomes the span with no rule written for
this platform. The process's meters are left alone because neither kind
gains: the runtime's are one heap and one thread pool, which a host
dimension would misreport, and MassTransit's instruments are static, tagged
by the library with the queue a measurement is for, which is one host's
already. A measurement has no hook where a context could be read, and a view
cannot add a tag from one.
**Consequences.** A trace names its hosts again: a request to one host's
port, a consumer, a background pass, a query, an outgoing call, a Redis
command and the two sides of a call answered in process each carry the host
that did it, and a search by service reads as in the other form wherever
the collector regroups. A service graph does so only for a hop that still
crosses a wire or the broker: a call answered in process has no client or
server span to draw an edge from
([ADR-227](ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md)),
so its owner's work shows inside the caller's. A collector that does not
regroup sees one resource and the attribute on the span. Every span the
provider records
pays one read of the context and one tag, measured at some fifty
nanoseconds and eighty bytes beside the three hundred nanoseconds a span
with nothing on it takes to start and stop; an unrecorded span pays
nothing, as the SDK calls no processor for it. Setting the Redis
instrumentation's `Enrich` keeps a session's commands until their parent
span ends, which is that instrumentation's documented older behaviour and
holds a little more for a little longer. The rule rests on two things a
library could move, each held by `SpanHostTests`: that a hosted service's
work inherits the context of `StartAsync`, MassTransit's receive loop among
it, and that the server's span is the one the hosting layer hands a
request's first middleware. That the owner of a call in process is entered
under its own name is held there too; that the caller's context does not
flow into it is ADR-227's and no test here holds it. A span started on a
thread a host made before it was started, or
across a flow some library suppresses, is unstamped, and none was found in a
walked order. `OTEL_SERVICE_NAME` set for the process names every host
alike, as it already does their logs and meters, and so the attribute too; a
host's own is set under its `Hosts:<name>` subtree. The other attributes of
a regrouped span's resource stay the process's. The rules, panels and SLO
queries under `deploy/observability/` select by service only series a host's
own meter factory made, so they read in this form what they read in the
other, which ADR-226 declined to claim; what does not is the stress
summary's use of the two process-owned meters, which that tree's README
states.

**Amended by
[ADR-239](ADR-239-that-a-call-in-process-keeps-its-callers-context-out-is-held-by-inprocessgrpctests-amending-adr-237.md)**:
`InProcessGrpcTests` holds that the caller's context does not flow into the
owner of a call in process. This record is otherwise unchanged.

**Amended by
[ADR-243](ADR-243-in-adr-237-a-hosts-name-is-its-service-name-and-the-hosts-subtree-is-keyed-by-its-row-amending-adr-237.md)**:
the name `SpanHost` holds and stamps is the host's service name, while the
`<name>` of `Hosts:<name>`, and the name its Redis connections are handed
over under, is its key in `HostTable`. This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
