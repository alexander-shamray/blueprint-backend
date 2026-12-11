# Features

What the platform does, in one page. Each line names a capability and the
owner that states it; the owner is the authority, and this page restates no
value it holds. The services are a reference domain an adopter replaces
([ADR-062](backend-architecture/adr/ADR-062-the-domain-is-a-reference-implementation.md));
Appendix E §E.1 is their roster.

## Reference services

- **Catalog**: product drafts, publication and suspension, names and text per
  locale, a gallery, a category tree and typo-tolerant search
  (`src/Services/Catalog`, [§3.2](backend-architecture/03-bounded-contexts.md)).
- **Ordering**: orders and the fulfilment saga, packing before despatch, and an
  order amended to what was packed
  ([§9.6](backend-architecture/09-messaging.md),
  [ADR-319](backend-architecture/adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)).
- **Inventory**: stock per location and batch, reservations, and an expiry
  sweep
  ([ADR-318](backend-architecture/adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)).
- **Payments**: provider channels behind one neutral protocol, capture on
  despatch, refunds, payment on delivery and a reconciliation worker
  (`src/Services/Payments`, §3.2).
- **Shipping**, **Notifications** (mail, push and SMS) and **Privacy**
  (erasure across every holder): `src/Services/`, §3.2.
- **Web BFF**: the buyer's order view and its live stream, the checkout quote,
  saved addresses and image upload (`src/BFF/Web.Bff`).

## Building blocks

- Typed identifiers, value objects, aggregates and domain events
  ([§5](backend-architecture/05-tactical-ddd.md)).
- CQRS with its own dispatcher and pipeline behaviours
  ([§6](backend-architecture/06-cqrs.md)).
- Database per service, EF Core writes, Dapper reads, migrations as a job
  ([§7](backend-architecture/07-persistence.md),
  [ADR-001](backend-architecture/adr/ADR-001-database-per-service.md)).
- Redis caching that is never the store of record, and idempotency keys
  ([§8](backend-architecture/08-caching-redis.md)).
- Published as packages an adopter's own services build on
  ([ADR-263](backend-architecture/adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)).

## Messaging

- Asynchronous by default, with a transactional outbox, an inbox for
  idempotent consumers and contracts versioned by namespace
  ([§9](backend-architecture/09-messaging.md),
  [ADR-002](backend-architecture/adr/ADR-002-async-messaging-as-the-default.md),
  [ADR-012](backend-architecture/adr/ADR-012-contracts-versioned-by-namespace.md)).
- Sagas whose timeouts the broker schedules, and dead-letter replay
  ([ADR-021](backend-architecture/adr/ADR-021-saga-timeouts-are-scheduled-by-the-broker.md),
  `tools/dead-letters`).

## Edge, identity and security

- A YARP gateway with rate limiting, correlation, problem details and security
  headers ([§10](backend-architecture/10-api-gateway.md),
  [ADR-008](backend-architecture/adr/ADR-008-yarp-as-the-gateway.md)).
- Keycloak as the identity provider, sign-in by telephone and a one-time code,
  and permission-based authorisation that denies by default
  ([§11](backend-architecture/11-identity-authorization.md),
  [ADR-009](backend-architecture/adr/ADR-009-keycloak-not-a-hand-built-identity-service.md),
  [ADR-303](backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)).
- Secrets handled as [`secrets.md`](secrets.md) says, and personal data as
  [`personal-data.md`](personal-data.md) says.

## Observability

- OpenTelemetry traces, domain metrics, structured logs, health checks,
  alerts, SLOs and a runbook per alert
  ([§13](backend-architecture/13-observability.md), [`runbooks/`](runbooks/)).
- Alert rules and dashboards shipped as an image
  ([ADR-279](backend-architecture/adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).

## Testing

- Test-first, with Testcontainers rather than in-memory providers, saga and
  contract tests, and a journey test across the services
  ([§12](backend-architecture/12-test-strategy.md),
  [ADR-010](backend-architecture/adr/ADR-010-testcontainers-not-in-memory-providers.md),
  [ADR-093](backend-architecture/adr/ADR-093-the-journey-test-walks-one-order-across-the-services-and-asserts-that-they-converge.md)).
- Payment and carrier conformance suites a provider adapter is held to,
  published as images ([§12](backend-architecture/12-test-strategy.md),
  [ADR-259](backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md),
  [ADR-275](backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).

## Running and delivering it

- A Compose stack for local development, and a composite host that runs every
  host in one process
  ([§14](backend-architecture/14-local-development.md),
  [ADR-011](backend-architecture/adr/ADR-011-compose-baseline-aspire-optional.md),
  [ADR-226](backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
- CI, signed images with an SBOM, Helm charts and canary releases
  ([§15](backend-architecture/15-cicd-deployment.md),
  [ADR-022](backend-architecture/adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)).

## Tools

- A service scaffold and its removal, a payment-provider simulator, game days,
  BFF event replay and dead-letter handling, each under `tools/` and argued in
  [`repo-map.md`](repo-map.md).
