# Tech stack

What this repository is built with, the protocols it speaks and the practices
it holds itself to; [`FEATURES.md`](FEATURES.md) is what it does. No version
is repeated here: [`Directory.Packages.props`](../Directory.Packages.props)
pins every NuGet package, [`global.json`](../global.json) the SDK,
[`.config/dotnet-tools.json`](../.config/dotnet-tools.json) the .NET tools,
and each Dockerfile, Compose file, `pom.xml` and workflow its own.

## Languages

- **C#** on .NET, for every service, host, building block and test
  ([`src/`](../src/), [`tests/`](../tests/)).
- **Python**, for the CI gates, the operational tools and the agent harness,
  tested with `unittest` ([`.github/`](../.github/), [`tools/`](../tools/),
  [`.claude/scripts/`](../.claude/scripts/)).
- **JavaScript**, for the k6 SLO and stress runs
  ([`deploy/observability/`](../deploy/observability/README.md)).
- **Java**, for the Keycloak telephone sign-in authenticator, built with Maven
  ([`deploy/keycloak/phone-sign-in/`](../deploy/keycloak/phone-sign-in/README.md)).
- **SQL** (T-SQL), for Dapper reads and the SQL a migration carries, its
  joins held to the style guide by a gate
  ([`.github/sql-style-gate/`](../.github/sql-style-gate/README.md)).
- **Bash** and a little **PowerShell**, for smoke scripts, the harness's
  helpers and machine setup.

## Frameworks and libraries

- **ASP.NET Core minimal APIs**, not MVC controllers
  ([ADR-015](backend-architecture/adr/ADR-015-minimal-apis-not-mvc-controllers.md)).
- **Entity Framework Core** for writes and **Dapper** for reads
  ([ADR-005](backend-architecture/adr/ADR-005-ef-core-for-writes-dapper-for-reads.md)).
- **MassTransit** over RabbitMQ, its saga state machines included
  ([ADR-003](backend-architecture/adr/ADR-003-masstransit-v8-pinned.md)).
- **YARP** as the API gateway
  ([ADR-008](backend-architecture/adr/ADR-008-yarp-as-the-gateway.md)).
- **gRPC for .NET** with Protocol Buffers, under an Api's `Protos/`
  ([`pricing.proto`](../src/Services/Catalog/Catalog.Api/Protos/pricing.proto)).
- **FluentValidation** for input, and **Scrutor** for registration scanning.
- **Microsoft.Extensions.Http.Resilience** and **Polly**, for deadlines,
  retries and circuit breakers on outbound calls
  ([§9.7](backend-architecture/09-messaging.md#97-synchronous-calls)).
- **HybridCache** and **StackExchange.Redis**
  ([§8.2](backend-architecture/08-caching-redis.md#82-hybridcache)).
- **MailKit** for mail and the **AWS SDK for S3** for the object store.
- **The Anthropic SDK**, behind the assistant's provider-neutral core
  ([`Common.Assistant.Anthropic`](../src/BuildingBlocks/Common.Assistant.Anthropic/)).
- **OpenTelemetry .NET** with ASP.NET Core, HTTP, runtime, EF Core and Redis
  instrumentation, and **AspNetCore.HealthChecks** for SQL Server and Redis.
- No mediator library: the dispatcher and its pipeline are hand-written
  ([ADR-004](backend-architecture/adr/ADR-004-no-mediator-library.md)).

## Protocols

- **HTTP and REST**, versioned in the path, with problem-details errors
  ([`Common.Web`](../src/BuildingBlocks/Common.Web/),
  [§10.5](backend-architecture/10-api-gateway.md#105-error-responses)).
- **OpenAPI**, for the document an Api maps and for the neutral protocols
  spoken to third parties ([`protocols/`](protocols/README.md)).
- **gRPC**, for synchronous calls between services, at most one to an inbound
  request
  ([ADR-017](backend-architecture/adr/ADR-017-one-synchronous-hop.md)).
- **AMQP**, to RabbitMQ, with a broker identity per service
  ([ADR-036](backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)).
- **OAuth 2.0, OpenID Connect and JWT**, through Keycloak: bearer tokens at
  every host and client credentials between services
  ([§11](backend-architecture/11-identity-authorization.md),
  [`Common.Infrastructure/Identity`](../src/BuildingBlocks/Common.Infrastructure/Identity/)).
- **Server-sent events**, for a buyer's live order and the assistant's
  streamed turns
  ([`OrderEventStream`](../src/BFF/Web.Bff/Orders/OrderEventStream.cs),
  [`AssistantEndpoints`](../src/BFF/Web.Bff/Assistant/AssistantEndpoints.cs)).
- **Signed webhooks**: a payment provider's notifications are authenticated by
  signature ([`protocols/`](protocols/README.md),
  [ADR-241](backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
- **S3 with SigV4 pre-signed URLs**, for direct image upload
  ([`SigV4Presigner`](../src/BFF/Web.Bff/ProductImages/SigV4Presigner.cs)).
- **SMTP** for mail, and **APNs** and **FCM** for push
  ([`Notifications.Infrastructure/`](../src/Services/Notifications/Notifications.Infrastructure/)).
- **OTLP**, from every host to the OpenTelemetry Collector.
- **MCP**: the assistant's tools are described in its tool shape, though no
  MCP transport serves them yet, and the agent may query the code index over
  MCP, under a hook that judges each call
  ([`ToolDescriptor`](../src/BuildingBlocks/Common.Assistant/Tools/ToolDescriptor.cs),
  [`index-mcp-root.py`](../.claude/hooks/index-mcp-root.py)).

## Data and messaging

- **SQL Server**, one database per service, migrated by a job ahead of the
  hosts
  ([ADR-001](backend-architecture/adr/ADR-001-database-per-service.md),
  [ADR-007](backend-architecture/adr/ADR-007-migrations-as-a-pre-deploy-job.md)).
- **Redis**, for caching and idempotency, never as a store of record. The
  building block offers a distributed lock no service takes yet
  ([ADR-006](backend-architecture/adr/ADR-006-redis-for-cache-and-coordination-never-as-a-store-of-record.md)).
- **RabbitMQ**, with a transactional outbox before it and an inbox behind it
  ([§9](backend-architecture/09-messaging.md)).
- **An S3-compatible object store**, SeaweedFS locally
  ([ADR-106](backend-architecture/adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)).

## Infrastructure and containers

- **Docker**: multi-stage builds onto chiseled .NET images pinned by digest
  ([§15.2](backend-architecture/15-cicd-deployment.md#152-container-images)).
- **Docker Compose**, for the local stack, its overrides and the stress run
  ([`deploy/compose/`](../deploy/compose/README.md)).
- **Kubernetes and Helm**: a chart per deployable and an umbrella, with a
  default-deny NetworkPolicy for every workload. CI renders the charts and
  asserts what comes out, and installs every release on a throwaway cluster
  ([`deploy/helm/`](../deploy/helm/README.md),
  [`tools/cluster/`](../tools/cluster/README.md),
  [ADR-065](backend-architecture/adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)).
- **Keycloak** as the identity provider, its realm judged by a gate in CI and
  ahead of a rollout ([`deploy/keycloak/`](../deploy/keycloak/README.md),
  [ADR-042](backend-architecture/adr/ADR-042-the-deployed-realm-is-checked-at-deploy-time.md)).
- **WireMock.Net**, serving the local stack's third-party stand-ins, and
  **Mailpit**, catching its mail.

## Observability

- **OpenTelemetry** traces, metrics and logs, through the Collector to
  Grafana's LGTM stack locally
  ([§13](backend-architecture/13-observability.md)).
- **Grafana** dashboards and **Prometheus** alert rules, kept as code, and
  **k6** for the SLO and stress runs
  ([`deploy/observability/`](../deploy/observability/README.md)).
- **Structured logging with redaction**, correlation ids across hops, and
  liveness and readiness probes
  ([`Common.Web`](../src/BuildingBlocks/Common.Web/)).

## Testing

- **xUnit v3**, **Shouldly** and **NSubstitute**, run on
  Microsoft.Testing.Platform
  ([ADR-254](backend-architecture/adr/ADR-254-tests-run-on-microsofttestingplatform-v2-superseding-the-vstest-adapter-passage-of-121-2389.md)).
- **Testcontainers** for SQL Server, Redis, RabbitMQ and Keycloak, with no
  in-memory database or cache in their place, and **Respawn** to reset between
  tests. **MassTransit's test harness** runs the saga's coordination tests in
  memory
  ([ADR-010](backend-architecture/adr/ADR-010-testcontainers-not-in-memory-providers.md)).
- **ASP.NET Core's test host**, **WireMock.Net** and a fake `TimeProvider`.
- **NetArchTest** for the dependency rule, and **Stryker.NET** for mutation
  testing ([`/mutation-sweep`](../.claude/commands/mutation-sweep.md)).
- **Coverlet**, for a domain-coverage report that gates nothing
  ([`.github/coverage/`](../.github/coverage/README.md)).
- **`unittest`** for the gates and scripts, **JUnit** for the authenticator,
  and **Node's test runner** for the k6 helpers.

## CI and gates

- **GitHub Actions**, staged and path-filtered: format, build, integration
  tests against containers, then images to GHCR and packages to GitHub
  Packages ([`.github/workflows/`](../.github/workflows/),
  [§15.1](backend-architecture/15-cicd-deployment.md#151-pipeline)).
- **Warnings as errors** with the .NET analysers, and `.editorconfig` as a
  build input
  ([ADR-019](backend-architecture/adr/ADR-019-warnings-are-errors-and-the-editorconfig-is-a-build-input.md)).
- **Central package management with exact pins**
  ([§4.4](backend-architecture/04-solution-structure.md#44-pinning-the-toolchain-and-packages)).
- **Supply chain**: a licence register every package must be in, a secret
  scan, a NuGet audit, CodeQL and Dependabot, and images signed with cosign
  and published with an SBOM
  ([`.github/licence-gate/`](../.github/licence-gate/README.md),
  [`.github/secret-scan/`](../.github/secret-scan/README.md),
  [ADR-109](backend-architecture/adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)).
- **Gates over text and structure**, one directory each under
  [`.github/`](../.github/), its README owning its claim;
  [`repo-map.md`](repo-map.md) names them.

## Architecture and practices

- **Domain-driven design**: bounded contexts, aggregates, domain events and a
  context map ([§3](backend-architecture/03-bounded-contexts.md),
  [§5](backend-architecture/05-tactical-ddd.md)).
- **CQRS**, with read models and projections
  ([§6](backend-architecture/06-cqrs.md)).
- **Event-driven microservices**: a transactional outbox and inbox, and an
  orchestrated saga with compensation and broker-scheduled timeouts
  ([§9](backend-architecture/09-messaging.md),
  [ADR-021](backend-architecture/adr/ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)).
- **A backend for the front end** and an **API gateway** at the edge
  ([§10](backend-architecture/10-api-gateway.md)).
- **Idempotent writes**, a command id bound to its command's fingerprint
  ([ADR-057](backend-architecture/adr/ADR-057-a-command-id-is-bound-to-the-fingerprint-of-the-command-that-claimed-it.md)).
- **Ports and adapters** for third parties: payments, the carrier, SMS and
  external pricing each sit behind a versioned neutral protocol
  ([`protocols/`](protocols/README.md)).
- **Clean layering** held by tests
  ([§4.2](backend-architecture/04-solution-structure.md#42-the-dependency-rule)),
  and one process as an option through the composite host
  ([ADR-226](backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
- **Privacy by design**: events carry identifiers, not personal data
  ([ADR-035](backend-architecture/adr/ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)),
  and erasure reaches every holder
  ([§11.7](backend-architecture/11-identity-authorization.md)).
- **Architecture decision records**, and **one owner for every fact**
  ([Appendix A](backend-architecture/appendix-a-adrs.md),
  [`change-locality.md`](change-locality.md)).

## Developer tooling and the agent harness

- **Claude Code**, with commands, agents and hooks ([`.claude/`](../.claude/)).
- **A shared harness**, synced from a repository of its own and held by a
  drift gate ([`.harness/`](../.harness/),
  [`.github/harness-drift/`](../.github/harness-drift/README.md)).
- **A local hybrid code index** the agent queries before it reads files
  ([`.claude/skills/codebase-index/`](../.claude/skills/codebase-index/)).
- **Measurements** of CI cost and of the agent's token use
  ([`tools/ci-cost/`](../tools/ci-cost/README.md),
  [`tools/token-usage/`](../tools/token-usage/README.md)).

## Skills the work shows

Each line names where to look.

- **Distributed system design**: a domain cut into services, a choice of where
  a call is synchronous, and data kept consistent across them by an outbox, an
  inbox and a saga ([§2.4](backend-architecture/02-architecture-at-a-glance.md#24-the-consistency-model),
  [§9](backend-architecture/09-messaging.md)).
- **Domain-driven design and CQRS** in compiled code, not only described
  ([`src/Services/Ordering/`](../src/Services/Ordering/)).
- **Reliability engineering**: idempotency, deadlines, retries, circuit
  breakers, operator switches and dead-letter handling
  ([§9.8](backend-architecture/09-messaging.md#98-failure-handling),
  [`tools/dead-letters/`](../tools/dead-letters/README.md)).
- **Security and privacy**: OAuth 2.0 and OpenID Connect, authorisation that
  denies by default, a broker identity per service, supply-chain gates and
  erasure across services ([§11](backend-architecture/11-identity-authorization.md)).
- **Test-driven development** against real infrastructure in containers, with
  contract, conformance, architecture and mutation testing
  ([§12](backend-architecture/12-test-strategy.md)).
- **Observability and operations**: OpenTelemetry, dashboards, alerts and SLOs
  as code, runbooks and game days
  ([§13](backend-architecture/13-observability.md),
  [`tools/game-day/`](../tools/game-day/README.md)).
- **CI/CD design**: staged, path-filtered pipelines, and gates with suites of
  their own ([`.github/pipeline-gate/`](../.github/pipeline-gate/README.md)).
- **Containers and Kubernetes**: Docker, Compose and Helm, the charts rendered
  and checked, and every release installed on a throwaway cluster in CI ([`deploy/`](../deploy/)).
- **Technical writing**: a specification kept consistent with its code through
  decision records and one owner for a fact
  ([the blueprint](backend-architecture/README.md)).
- **AI-assisted engineering**: an assistant built into the product and
  published as packages, and an agent harness that takes a change from issue
  to merge under guard rails
  ([`Common.Assistant`](../src/BuildingBlocks/Common.Assistant/),
  [`harness-boundaries.md`](harness-boundaries.md)).
