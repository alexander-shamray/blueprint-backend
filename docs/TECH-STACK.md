# Tech stack

The technical profile of this repository: what it is built with, the
protocols it speaks, and the practices it holds itself to.
[`FEATURES.md`](FEATURES.md) is what the product does. Versions are not
repeated here: [`Directory.Packages.props`](../Directory.Packages.props) pins
every NuGet package, [`global.json`](../global.json) the SDK,
[`.config/dotnet-tools.json`](../.config/dotnet-tools.json) the .NET tools, and
each Dockerfile, Compose file and workflow its own images and actions.

## Languages

- **C#** on .NET, for every service, host, building block and test
  ([`src/`](../src/), [`tests/`](../tests/)).
- **Python**, for the CI gates, the operational tools and the agent harness's
  scripts, each with its own test suite ([`.github/`](../.github/),
  [`tools/`](../tools/), [`.claude/scripts/`](../.claude/scripts/)).
- **JavaScript**, for the k6 SLO and stress runs
  ([`deploy/observability/`](../deploy/observability/README.md)).
- **Java**, for the Keycloak telephone sign-in authenticator, built with
  Maven ([`deploy/keycloak/phone-sign-in/`](../deploy/keycloak/phone-sign-in/README.md)).
- **SQL** (T-SQL) for Dapper reads and the SQL a migration carries, and
  **Bash** for smoke scripts.

## Frameworks and libraries

- **ASP.NET Core minimal APIs**, not MVC controllers
  ([ADR-015](backend-architecture/adr/ADR-015-minimal-apis-not-mvc-controllers.md)).
- **Entity Framework Core** for writes and **Dapper** for reads
  ([ADR-005](backend-architecture/adr/ADR-005-ef-core-for-writes-dapper-for-reads.md)).
- **MassTransit** over RabbitMQ, including its saga state machines
  ([ADR-003](backend-architecture/adr/ADR-003-masstransit-v8-pinned.md)).
- **YARP** as the API gateway
  ([ADR-008](backend-architecture/adr/ADR-008-yarp-as-the-gateway.md)).
- **gRPC for .NET** with Protocol Buffers, under each Api's `Protos/`.
- **FluentValidation**, **Scrutor** for registration scanning,
  **Microsoft.Extensions.Http.Resilience** and **Polly** for outbound calls,
  **HybridCache** and **StackExchange.Redis**.
- **MailKit** for mail and the **AWS SDK for S3** for the object store.
- **The Anthropic SDK**, behind the assistant's provider-neutral core
  ([`Common.Assistant.Anthropic`](../src/BuildingBlocks/Common.Assistant.Anthropic/)).
- **OpenTelemetry .NET** with ASP.NET Core, HTTP, runtime, EF Core and Redis
  instrumentation, and **AspNetCore.HealthChecks** for SQL Server and Redis.
- No mediator library — the dispatcher and its pipeline are hand-written
  ([ADR-004](backend-architecture/adr/ADR-004-no-mediator-library.md)).

## Protocols

- **HTTP and REST**, versioned under `/v1/`, with problem-details error
  responses ([`Common.Web`](../src/BuildingBlocks/Common.Web/)).
- **OpenAPI**, for the document each service's Api maps and for the neutral
  protocols spoken to a third party's stand-in
  ([`docs/protocols/`](protocols/README.md)).
- **gRPC**, for the one synchronous hop between services
  ([ADR-017](backend-architecture/adr/ADR-017-one-synchronous-hop.md)).
- **AMQP**, to RabbitMQ, with a broker identity per service
  ([ADR-036](backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
- **OAuth 2.0, OpenID Connect and JWT**, through Keycloak: bearer tokens at
  every host and client credentials between services
  ([§11](backend-architecture/11-identity-authorization.md),
  [`Common.Infrastructure/Identity`](../src/BuildingBlocks/Common.Infrastructure/Identity/)).
- **Server-sent events**, for a buyer's live order status and the
  assistant's streamed turns
  ([`OrderEventStream`](../src/BFF/Web.Bff/Orders/OrderEventStream.cs),
  [`AssistantEndpoints`](../src/BFF/Web.Bff/Assistant/AssistantEndpoints.cs)).
- **Signed webhooks**: a payment provider's notifications are authenticated
  by signature ([`docs/protocols/`](protocols/README.md)).
- **S3 with SigV4 pre-signed URLs**, for direct image upload
  ([`src/BFF/Web.Bff/ProductImages/`](../src/BFF/Web.Bff/ProductImages/)).
- **SMTP**, for mail notifications.
- **OTLP**, from every host to the OpenTelemetry Collector.
- **MCP**: the assistant's tool descriptors carry MCP's tool annotations, and
  the agent queries the code index as an MCP server
  ([`ToolDescriptor`](../src/BuildingBlocks/Common.Assistant/Tools/ToolDescriptor.cs),
  [`.claude/skills/codebase-index/`](../.claude/skills/codebase-index/)).

## Data stores and messaging

- **SQL Server**, one database per service, migrated by a pre-deploy job
  ([ADR-001](backend-architecture/adr/ADR-001-database-per-service.md),
  [ADR-007](backend-architecture/adr/ADR-007-migrations-as-a-pre-deploy-job.md)).
- **Redis**, for caching, distributed locks and idempotency, never as a store
  of record
  ([ADR-006](backend-architecture/adr/ADR-006-redis-for-cache-and-coordination-never-as-a-store-of-record.md)).
- **RabbitMQ**, with a transactional outbox and inbox in front of it
  ([`Common.Infrastructure`](../src/BuildingBlocks/Common.Infrastructure/)).
- **An S3-compatible object store**, SeaweedFS locally
  ([`deploy/compose/`](../deploy/compose/README.md)).

## Infrastructure and containers

- **Docker**: multi-stage builds onto chiseled .NET images pinned by
  digest — ASP.NET for a host that serves HTTP, the runtime for the rest —
  one image per .NET deployable.
- **Docker Compose** for the local stack, its overrides and the stress runs
  ([`deploy/compose/`](../deploy/compose/README.md)).
- **Kubernetes and Helm**: a chart per deployable and an umbrella, with a
  default-deny NetworkPolicy for every workload
  ([`deploy/helm/`](../deploy/helm/README.md),
  [ADR-065](backend-architecture/adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)).
- **Keycloak** as the identity provider, with a realm checked at deploy time
  ([`deploy/keycloak/`](../deploy/keycloak/README.md)).
- **WireMock.Net** stand-ins for the payment provider, carrier, SMS and push
  services ([`deploy/compose/`](../deploy/compose/README.md)).

## Observability

- **OpenTelemetry** traces, metrics and logs, through the Collector to
  Grafana's LGTM stack ([§13](backend-architecture/13-observability.md)).
- **Grafana dashboards and alert rules as code**, an SLO run and a stress
  run in **k6**, all held together by a checker
  ([`deploy/observability/`](../deploy/observability/README.md)).
- **Structured logging with redaction**, correlation IDs across hops, and
  liveness and readiness probes ([`Common.Web`](../src/BuildingBlocks/Common.Web/)).

## Testing tools

- **xUnit v3** on Microsoft.Testing.Platform, **Shouldly** and
  **NSubstitute**.
- **Testcontainers** for SQL Server, Redis, RabbitMQ and Keycloak, never an
  in-memory substitute, and **Respawn** to reset between tests
  ([ADR-010](backend-architecture/adr/ADR-010-testcontainers-not-in-memory-providers.md)).
- **ASP.NET Core TestHost**, **WireMock.Net** and a fake `TimeProvider`.
- **NetArchTest** for the dependency rule, and **Stryker.NET** for mutation
  testing ([`.claude/commands/mutation-sweep.md`](../.claude/commands/mutation-sweep.md)).
- **coverlet** for the domain-coverage report
  ([`.github/coverage/`](../.github/coverage/README.md)).
- **Python's `unittest`** for every gate and script, and **Node's test
  runner** for the k6 helpers.

## CI/CD and quality gates

- **GitHub Actions**, with a staged, path-filtered pipeline: format, build,
  container integration tests, images to GHCR and NuGet packages
  ([`.github/workflows/`](../.github/workflows/),
  [§15.1](backend-architecture/15-cicd-deployment.md)).
- **Warnings as errors** with the .NET analysers, and `.editorconfig` as a
  build input
  ([ADR-019](backend-architecture/adr/ADR-019-warnings-are-errors-and-the-editorconfig-is-a-build-input.md)).
- **Central package management with exact pins**
  ([`Directory.Packages.props`](../Directory.Packages.props)).
- **Supply chain**: a licence register every package must appear in, a
  secret scan, NuGet audit, CodeQL and Dependabot
  ([`.github/licence-gate/`](../.github/licence-gate/README.md),
  [`.github/secret-scan/`](../.github/secret-scan/README.md)).
- **Text gates, each tested before it runs**: change-class locality, commit
  form, closure, messaging, pipeline, duplication, SQL style, comments, ADR
  index, workflow lint and harness drift, each owning its claim in its
  README under [`.github/`](../.github/).
- **A canary rollout** as data and one decision function, tested but not yet
  run against a cluster ([`deploy/canary/`](../deploy/canary/README.md)).

## Architecture patterns and practices

- **Domain-driven design**: bounded contexts, aggregates, domain events and
  a context map ([§3](backend-architecture/03-bounded-contexts.md),
  [§5](backend-architecture/05-tactical-ddd.md)).
- **CQRS**, with read models and projections
  ([§6](backend-architecture/06-cqrs.md)).
- **Event-driven microservices**: asynchronous messaging by default, a
  transactional outbox and inbox, and an orchestrated saga with compensation
  and broker-scheduled timeouts
  ([§9](backend-architecture/09-messaging.md)).
- **Backend-for-frontend** and an **API gateway** at the edge.
- **Idempotent writes**, keyed by a command id bound to its fingerprint
  ([ADR-057](backend-architecture/adr/ADR-057-a-command-id-is-bound-to-the-fingerprint-of-the-command-that-claimed-it.md)).
- **Ports and adapters** for third parties, each behind a versioned neutral
  protocol.
- **Clean layering** enforced by tests, and a **modular monolith option**:
  every host in one process
  ([ADR-226](backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
- **Privacy by design**: events carry identifiers, not personal data, and
  erasure runs across every holder
  ([ADR-035](backend-architecture/adr/ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)).
- **Architecture decision records** and a **single-owner rule** for every
  fact ([Appendix A](backend-architecture/appendix-a-adrs.md),
  [`docs/change-locality.md`](change-locality.md)).

## Developer tooling and AI-agent harness

- **Claude Code** with project slash commands, read-only reviewer and
  auditor agents, guard hooks and tested helper scripts
  ([`.claude/`](../.claude/)).
- **A shared harness** synced from its own repository and held by a drift
  gate ([`.harness/`](../.harness/),
  [`.github/harness-drift/`](../.github/harness-drift/README.md)).
- **A local hybrid code index** the agent queries before reading files
  ([`.claude/skills/codebase-index/`](../.claude/skills/codebase-index/)).
- **A service scaffold** and its inverse
  ([`tools/new-service/`](../tools/new-service/README.md),
  [`tools/remove-service/`](../tools/remove-service/README.md)), and
  measurements of CI cost and agent token use
  ([`tools/ci-cost/`](../tools/ci-cost/README.md),
  [`tools/token-usage/`](../tools/token-usage/README.md)).

## Skills demonstrated

- **Distributed system design**: decomposing a domain into services, choosing
  where a call is synchronous, and keeping data consistent across services
  with an outbox, an inbox and a saga.
- **Domain-driven design and CQRS**, applied in compiled code rather than
  only described.
- **Reliability engineering**: idempotency, deadlines, retries with
  resilience policies, operator kill switches and dead-letter handling.
- **Security and privacy**: OAuth 2.0 and OpenID Connect, deny-by-default
  authorisation, per-service broker identity, supply-chain gates and
  cross-service erasure.
- **Test-driven development** against real infrastructure in containers,
  with contract, conformance, architecture and mutation testing.
- **Observability and operations**: OpenTelemetry, dashboards, alerts and
  SLOs as code, runbooks and game days.
- **CI/CD design**: staged, path-filtered pipelines and gates that are
  themselves tested, so none silently stops covering what it guards.
- **Containers and Kubernetes**: Docker, Compose and Helm.
- **Technical writing**: a specification kept consistent with its code
  through decision records and a single-owner rule.
- **AI-assisted engineering**: an LLM assistant shipped as a product feature
  and published as packages, and an agent harness that runs the change loop
  under guard rails.
