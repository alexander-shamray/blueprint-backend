# Features

What this repository does for the people who use it — shoppers, sellers,
operators, the developer who adopts it and the agent that works on it.
`blueprint-backend` is a reference architecture for ASP.NET Core
microservices, written as a specification
([the blueprint](backend-architecture/README.md)) and as the C# solution
that honours it. Its e-commerce domain is a working example an adopter
replaces, while the building blocks, gates, scaffold and operating contract
are what they keep
([ADR-062](backend-architecture/adr/ADR-062-the-domain-is-a-reference-implementation.md)).
[`TECH-STACK.md`](TECH-STACK.md) is the technical profile; this file is what
the product does, and each item links to where it lives.

## Shopping

- **Browse and search the catalogue without signing in.** Products are
  listed with a search, a closed set of sorts and cursor paging, with search
  suggestions and a product's own page
  ([`ProductEndpoints`](../src/Services/Catalog/Catalog.Api/Endpoints/ProductEndpoints.cs),
  [ADR-073](backend-architecture/adr/ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)).
- **A checkout quote, then an order.** The basket is priced by the server,
  never the client, and placing an order starts its fulfilment
  ([`CheckoutEndpoints`](../src/BFF/Web.Bff/Endpoints/CheckoutEndpoints.cs),
  [Appendix E.4.3](backend-architecture/appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)).
- **Order history and live order status.** A buyer reads their orders from a
  projection the BFF keeps, and follows one order's progress as a server-sent
  event stream that ends when the order is delivered
  ([`OrderEventStream`](../src/BFF/Web.Bff/Orders/OrderEventStream.cs),
  [ADR-051](backend-architecture/adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)).
- **Cancel an order**, with stock released and any payment refunded or
  declined as the order's state requires
  ([`OrderEndpoints`](../src/BFF/Web.Bff/Endpoints/OrderEndpoints.cs),
  [Appendix E.6.6](backend-architecture/appendix-e-reference-domain.md#e66-the-cancel-walk-through)).
- **Complete a pending payment.** When the provider needs the customer to
  act, the customer is given the action to take
  ([ADR-235](backend-architecture/adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)).
- **Saved delivery addresses**
  ([`SavedAddressEndpoints`](../src/BFF/Web.Bff/Endpoints/SavedAddressEndpoints.cs),
  [ADR-107](backend-architecture/adr/ADR-107-the-bff-keeps-a-customers-saved-delivery-address-and-an-erasure-deletes-it-473.md)).
- **Notifications by mail, SMS and push** on each order event
  `ConsentVocabulary.ServiceTopics` names, with a preference per topic and
  channel and push devices registered per installation
  ([`ConsentVocabulary`](../src/Services/Notifications/Notifications.Application/Preferences/ConsentVocabulary.cs),
  [`PreferenceEndpoints`](../src/BFF/Web.Bff/Endpoints/PreferenceEndpoints.cs),
  [`DeviceEndpoints`](../src/BFF/Web.Bff/Endpoints/DeviceEndpoints.cs),
  [ADR-120](backend-architecture/adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)).
- **Sign in by telephone and a one-time code**, through the platform's own
  Keycloak authenticator
  ([`deploy/keycloak/phone-sign-in/`](../deploy/keycloak/phone-sign-in/README.md),
  [ADR-303](backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)).
- **An AI shopping assistant.** A signed-in customer holds a conversation
  whose answers stream back and which can read products, stock and their own
  orders through scoped tools, with personal data redacted
  ([`src/BFF/Web.Bff/Assistant/`](../src/BFF/Web.Bff/Assistant/),
  [ADR-151](backend-architecture/adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)).

## Selling and catalogue management

- **Draft, publish and withdraw a product.** A seller creates a draft, sets
  its name, text, attributes, category, price, external identifiers and the
  shortest shelf life a unit may ship with, publishes it, reads their own
  list, and withdraws it for good
  ([`ProductEndpoints`](../src/Services/Catalog/Catalog.Api/Endpoints/ProductEndpoints.cs),
  [ADR-074](backend-architecture/adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)).
- **Product images by direct upload.** The BFF issues a pre-signed URL and
  the image goes straight to an S3-compatible store, then into the
  product's gallery
  ([`src/BFF/Web.Bff/ProductImages/`](../src/BFF/Web.Bff/ProductImages/),
  [ADR-106](backend-architecture/adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)).
- **Categories and suspension.** An administrator manages categories and can
  suspend a product and resume it
  ([`src/Services/Catalog/Catalog.Api/Endpoints/`](../src/Services/Catalog/Catalog.Api/Endpoints/)).

## Fulfilment, stock and payments

- **An order fulfilment process.** Placing an order reserves stock,
  authorises payment, confirms the order, waits for despatch and marks it
  shipped, compensating on failure and giving up on each wait at a timeout
  ([Appendix E.5.3](backend-architecture/appendix-e-reference-domain.md#e53-the-fulfilment-saga)).
- **Stock by location and batch.** Inventory administrators create and
  enable locations, rank them, set where stock comes from, and release or
  reinstate a reservation
  ([`src/Services/Inventory/Inventory.Api/Endpoints/`](../src/Services/Inventory/Inventory.Api/Endpoints/),
  [ADR-317](backend-architecture/adr/ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md),
  [ADR-318](backend-architecture/adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)).
- **Payments through a provider port.** Authorisation, capture and refund run
  against a payment provider behind one versioned, neutral protocol, and the
  provider's signed notifications are applied once
  ([`src/Services/Payments/`](../src/Services/Payments/),
  [`docs/protocols/`](protocols/README.md),
  [ADR-234](backend-architecture/adr/ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)).
- **Operator refunds.** A refund has its own identity and lifecycle, issued
  by a payments administrator
  ([ADR-258](backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
- **Shipping with carrier tracking.** A worker hands shipments to a carrier
  and records its tracking events through despatch and delivery
  ([`src/Services/Shipping/`](../src/Services/Shipping/)).

## Privacy

- **Erasure of a customer's personal data across every service.** A
  privacy officer opens an erasure request; each holder erases its own rows
  and reports back, the request can be reissued or its responders amended,
  and the closed request is kept as evidence
  ([`src/Services/Privacy/`](../src/Services/Privacy/),
  [`docs/personal-data.md`](personal-data.md),
  [Appendix E.6.9](backend-architecture/appendix-e-reference-domain.md#e69-personal-data-erasure)).
- **An incident procedure** for a personal-data breach, opening on the
  reporting clock ([`docs/personal-data-incident.md`](personal-data-incident.md)).

## Operating the platform

- **Switch parts off without a deploy.** An operator turns off a gateway
  route, a message endpoint or a worker from a file that reloads; a switched
  route answers at the edge and readiness reports what is off
  ([ADR-113](backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md),
  [ADR-119](backend-architecture/adr/ADR-119-an-operator-switches-a-gateway-route-from-a-file-that-reloads-and-the-gateway-chart-renders-it-1022.md)).
- **Dashboards and alerts.** Golden-signal, outbox and correlation
  dashboards, and alert rules, each alert paired with a runbook
  ([`deploy/observability/`](../deploy/observability/README.md),
  [`docs/runbooks/`](runbooks/README.md)).
- **Game days.** One command causes an alert on the local stack, checks that
  it fires and runs its runbook's first step
  ([`tools/game-day/`](../tools/game-day/README.md)).
- **Dead letters and replay.** Inspect, replay or discard a failed message,
  and rebuild the BFF's order read from the publishers' outboxes
  ([`tools/dead-letters/`](../tools/dead-letters/README.md),
  [`tools/bff-replay/`](../tools/bff-replay/README.md)).
- **SLO and stress runs**, measuring the platform against its starting SLOs
  and finding where throughput bends
  ([`deploy/observability/`](../deploy/observability/README.md),
  [§13.7](backend-architecture/13-observability.md#137-starting-slos)).
- **A canary release, designed but not yet deployed.** The rollout decision
  is data and one tested function; its README says it has never reached a
  cluster ([`deploy/canary/`](../deploy/canary/README.md)).

## Adopting and developing

- **The whole platform locally in one command**, with stand-ins for the
  payment provider, carrier, SMS and push services, and a script that walks
  one order through it end to end
  ([`deploy/compose/`](../deploy/compose/README.md)).
- **All hosts in one process.** A composite host runs every service in a
  single process for a smaller footprint
  ([`src/Composite/`](../src/Composite/Platform.Composite/),
  [ADR-226](backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
- **Add or remove a service with one command.** The scaffold renders a new
  service from a template and wires it in; its inverse takes a reference
  service out ([`tools/new-service/`](../tools/new-service/README.md),
  [`tools/remove-service/`](../tools/remove-service/README.md)).
- **Deployable to Kubernetes**, with a Helm chart per deployable and an
  umbrella ([`deploy/helm/`](../deploy/helm/README.md)).
- **The assistant as reusable packages.** Its core and its provider adapter
  are published as NuGet packages another product can consume
  ([ADR-149](backend-architecture/adr/ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md)).

## Working on the repository with an AI agent

- **From issue to merged pull request.** `/ship` branches, commits, opens the
  pull request, runs review rounds and merges; `/dispatch` drains a backlog
  overnight with headless executors
  ([`.claude/commands/`](../.claude/commands/)).
- **Automated audits.** Bug, security and mutation sweeps file an issue per
  confirmed finding, and `/validate-blueprint` checks the specification
  against itself and the code
  ([`.claude/commands/`](../.claude/commands/), [`.claude/agents/`](../.claude/agents/)).
- **Guard rails.** Hooks refuse unsafe git and edit forms, and a gate holds
  every pull request to the change class and touch set it declares
  ([`.claude/hooks/`](../.claude/hooks/),
  [`docs/change-locality.md`](change-locality.md)).

## Documentation

- **The blueprint.** Chapters from bounded contexts to deployment, decision
  records, a licence register, the delivery plan and the reference domain
  ([`docs/backend-architecture/`](backend-architecture/README.md)).
- **A map, a style guide and operational documents.** What every entry in
  the tree is ([`docs/repo-map.md`](repo-map.md)), one dialect for prose
  and code ([`docs/style-guide.md`](style-guide.md)), and how secrets
  reach a pod and are rotated ([`docs/secrets.md`](secrets.md)).
