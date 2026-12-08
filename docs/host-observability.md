# What a host built on the building blocks is observed for

**What such a host calls, where it sends, which of the platform's alert rules
then cover it, and what it still does not get.** It is written for a service in
another repository, which restores the blocks as packages
([ADR-263](backend-architecture/adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)),
and it holds for one scaffolded here.

This file is the operational half of
[§13](backend-architecture/13-observability.md), as [`docs/secrets.md`](secrets.md)
is of §15.4, so **§13 wins wherever the two disagree**. Thresholds are the
[rule file](../deploy/observability/alerts/platform-alerts.yaml)'s, and what
each instrument measures is §13.3's and §13.6's.

## What the host calls

Catalog is the worked example:
[`Program.cs`](../src/Services/Catalog/Catalog.Api/Program.cs) for the host,
[`AddCatalogApplication`](../src/Services/Catalog/Catalog.Application/DependencyInjection.cs)
and
[`AddCatalogInfrastructure`](../src/Services/Catalog/Catalog.Infrastructure/DependencyInjection.cs)
for the rest. Three rows have theirs elsewhere: the call to a peer in the BFF's
[`Program.cs`](../src/BFF/Web.Bff/Program.cs), the command row in Ordering's
[messaging](../src/Services/Ordering/Ordering.Infrastructure/Messaging/DependencyInjection.cs)
registration, and the process row in its
[infrastructure](../src/Services/Ordering/Ordering.Infrastructure/DependencyInjection.cs)
registration and its
[endpoints](../src/Services/Ordering/Ordering.Api/Endpoints/OrderEndpoints.cs).

| To get | The host calls or registers |
|---|---|
| Logs, HTTP and runtime metrics, and spans for requests, outbound HTTP and EF Core | `AddObservability`, which `AddCommonWebDefaults` calls |
| Spans for Redis | `AddRedisConnections` |
| A correlation id on a request's response, in its problem body and on each log line written below the middleware, which the exception handler's own are not | `UseCorrelationId`, directly below `UseExceptionHandler` ([§10.4](backend-architecture/10-api-gateway.md)); the problem body is `AddCommonProblemDetails`, which `AddCommonWebDefaults` calls |
| The same id on a call to a peer | `CorrelationIdHandler` on each named client a request calls |
| `request.duration`, by command or query | `AddDispatcher`, `RequestMetrics`, and `LoggingBehavior<,>` as the first `IPipelineBehavior<,>` |
| One trace from a request, through the broker, to each consumer | MassTransit's bus on both sides; to publish, `OutboxPublisher` as `IIntegrationEventPublisher`, the table `OutboxMessageConfiguration` maps, `AddOutboxWake` and the hosted `OutboxDispatcher` ([§9.4](backend-architecture/09-messaging.md)) |
| `outbox.delivery.duration` | `MessagingMetrics`, with the dispatcher above |
| `projection.lag` | the same, and an `IProjectionHandler<>` for an event of the host's own |
| `outbox.oldest.age`, `outbox.pending.count` and `outbox.abandoned.count` | `IOutboxStats`, an `OutboxMeter` and `OutboxMetrics` |
| `messaging.delivery.lag` | `MessagingMetrics`, with each event consumed by `IntegrationEventConsumer<>` |
| `messaging.inbox.suppressed` | `MessagingMetrics`, with `UseInboxAndInMemoryOutbox` on the receive endpoint ([§9.8](backend-architecture/09-messaging.md)) |
| `command.domain_rejected` | `MessagingMetrics`, with each command consumed by `CommandConsumer<,>` |
| `business.process.overdue`, and one shape for reading an instance | `AddProcessStats` with the host's own `IProcessStats`, and `MapProcessState` over its own query ([ADR-277](backend-architecture/adr/ADR-277-a-process-answers-its-state-in-one-shape-and-one-gauge-says-how-long-past-its-limit-it-is-2527.md)) |

Two of these fail in silence, and a host elsewhere has no test of this
repository's to catch either:

- **A metrics type nothing constructs publishes nothing.** The host writes a
  hosted service that takes each one it registers, `OutboxMetrics` and
  `ProcessMetrics` above all, since nothing else asks for those two.
  [`MetricsInitialiser`](../src/Services/Catalog/Catalog.Infrastructure/Observability/MetricsInitialiser.cs)
  is Catalog's, and §13.6 says why.
- **A meter outside the host's prefix is collected by nothing.** The prefix is
  the first segment of the host's assembly name, so `Acme.Erp.Api` exports
  `Acme.*`, and its `OutboxMeter` has to be named under that.
  `OTEL_SERVICE_NAME` renames the host and leaves the prefix as it was
  ([§13.2](backend-architecture/13-observability.md)).

## Where it sends

**Everything leaves over OTLP, to the address `OTEL_EXPORTER_OTLP_ENDPOINT`
holds**, scheme included. With none set, the SDK exports to its default on the
host's own machine, and the host starts and serves as usual. A host on this
repository's [library chart](../deploy/helm/README.md) states it as
`observability.otlpEndpoint`, and names the collector as a peer in
`networkPolicy.telemetry.to`.

**The collector has to keep the host's name.** Each rule below that groups by
`service_name` needs the `service.name` resource attribute to reach Prometheus
as that label. The host reports its assembly's name, or `OTEL_SERVICE_NAME`
where that is set. A cluster's collector that meets
[ADR-224](backend-architecture/adr/ADR-224-the-deployed-collector-files-a-pods-telemetry-under-the-service-name-and-track-its-chart-states-2166-amending-adr-022.md)
deletes what the sender reports and reads the pod's
`resource.opentelemetry.io/service.name` annotation instead. The library chart
writes that annotation; **a pod deployed any other way has to carry it, or its
series have no name**.

The queue rules read no telemetry of the host's. They read the broker's own
exporter, so what they need is that the broker the host uses is scraped with
its metrics split by queue, as
[`deploy/compose/rabbitmq/Dockerfile`](../deploy/compose/rabbitmq/Dockerfile)
sets it. No chart here deploys a Prometheus, so whoever runs the cluster's loads
the rule file there (§13.8).

## Which rules then cover it

Each of these covers a host it has never heard of, with no rule of the host's
own:

| Alert | Finds the host by | Once the host has |
|---|---|---|
| `ErrorRateService` | `service_name`, any but the gateway's | `AddObservability` |
| `Latency` | `service_name` | `AddObservability` |
| `OutboxBrokerLaneStalled`, `OutboxLocalLaneStalled`, `OutboxGrowth` | `service_name` | `OutboxMetrics` |
| `OutboxAbandonedRows` | `service_name` and `lane` | `OutboxMetrics` |
| `DeliveryLagHigh` | `service_name` | `IntegrationEventConsumer<>` |
| `StuckProcess` | `service_name`, `process` and `state` | `AddProcessStats` |
| `ErrorQueueDepth`, `SkippedQueueDepth` | `queue`, by MassTransit's `_error` and `_skipped` suffixes | a receive endpoint on the scraped broker |
| `QueueBacklogGrowing` | `queue`, any without those suffixes | a receive endpoint on the scraped broker |
| `MigrationJobFailed` | `namespace` and `job_name`, for a name holding `-migrate` | a migration Job named so, in a cluster whose kube-state-metrics is scraped |

Every other rule in the file selects the gateway by name, or reads an
instrument only the reference domain publishes, and covers nothing else.

- **`owner` is fixed in the rule**
  ([§13.8](backend-architecture/13-observability.md)), so `owner: service` says a
  service's team is paged and never which. The deployment's own routing has to
  tell the teams apart, by `service_name` or `queue`.
- **`runbook_url` is a path in this repository.** The outbox, queue and
  golden-signal procedures hold for any host, and their examples are
  Ordering's. [`outbox-broker.md`](runbooks/outbox-broker.md) translates the
  names by this repository's convention; elsewhere the schema is the one the
  host gave `OutboxTable`.
  [`stuck-saga.md`](runbooks/stuck-saga.md) is Ordering's procedure past its
  first section, so a host that registers a process writes its own.

The two [dashboards](../deploy/observability/dashboards/) list a host the same
way: the golden signals once it serves a request, and the outbox once it
publishes a gauge or consumes an event.

## What it does not get

- **One id across requests and messages.** No message has a field for the
  request's id. An integration event carries `IIntegrationEvent.CorrelationId`,
  a business id the host's mapper chose
  ([§9.1](backend-architecture/09-messaging.md)), a command carries none, and
  the blocks open no log scope with either around a consumer. What joins the two
  sides is the trace id, which is on the log records of both.
- **The correlation id back, on a callback from an outside system.** A callback
  is a new request, so it has a new id unless the caller sends
  `X-Correlation-Id` with a value the middleware adopts. The blocks put no such
  header on a worker's HTTP call for the system to return, since
  `CorrelationIdHandler` copies from a request and there is none. Nor does the
  trace continue through the gateway, which takes no trace context from a caller
  ([ADR-083](backend-architecture/adr/ADR-083-the-edge-starts-a-root-trace-and-a-callers-trace-context-stops-there.md)).
  The host joins the two by the reference the callback carries, and logs it.
- **A view of its processes that it did not write.** The blocks give a
  process's state one shape, one route helper and one gauge. The query, the
  limit of each state and the permission are the host's, a state with no limit
  is watched by nothing, and nothing lists instances or shows them on a
  dashboard.
- **Lag for what it consumes another way.** A saga, a `CommandConsumer<,>` and a
  consumer of the host's own record no `messaging.delivery.lag`, so
  `DeliveryLagHigh` never sees them. The queue rules do.
- **The trace of a row a worker of its own claims later**, until the row maps
  `StagedTraceColumns`, its writer stamps them and the worker starts its pass
  from the `StagedTrace` they hold
  ([§9.4](backend-architecture/09-messaging.md)).
- **Spans for a source of its own, or for Dapper.** `SubscribeSources` names the
  sources it exports; a host adds its own with `WithTracing`, as
  `AddRedisConnections` does. Only SQL that goes through EF Core has a span.
- **Log lines on the console.** `AddObservability` removes every other logging
  provider, because the redactor works in the OTLP pipeline alone
  ([§13.4](backend-architecture/13-observability.md)).
- **An alert on silence.** Each rule above compares a series that is there. A
  host that exports nothing, or a gauge whose read fails for good, fires none of
  the rules that read it (§13.6).
- **A rule for its own business.** The host declares the instrument under its
  prefix and writes the rule and the runbook; `check.py` reads this
  repository's alone.
