# Features

What the platform does, in one page; [`TECH-STACK.md`](TECH-STACK.md) is what
it is built with. Each line names a capability and the owner that states it;
the owner is the authority, and this page restates no value it holds. The
services are a reference domain an adopter replaces
([ADR-062](backend-architecture/adr/ADR-062-the-domain-is-a-reference-implementation.md));
Appendix E §E.1 is their roster, and the
[blueprint's index](backend-architecture/README.md) is the specification. What
is designed and not running, or is off until a deployment turns it on, says so.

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
  ([ADR-318](backend-architecture/adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md),
  [ADR-328](backend-architecture/adr/ADR-328-a-reservation-line-names-its-location-and-a-sweep-on-one-replica-republishes-a-level-as-a-batch-passes-2497.md)).
- **Payments**: provider channels behind one neutral protocol, chosen by the
  customer at checkout, capture on despatch, refunds, a reconciliation worker,
  and payment on delivery as a channel a deployment adds
  (`src/Services/Payments`, §3.2,
  [ADR-271](backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md),
  [ADR-434](backend-architecture/adr/ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md)).
- **Shipping**, **Notifications** (mail, push and SMS) and **Privacy**
  (erasure across every holder): `src/Services/`, §3.2.
- **Receipts**: a fiscal receipt for each sale and each refund, issued through a
  fiscal channel behind a neutral protocol, chosen by how it was paid, with a
  person told of one that cannot be, or is late. The customer is told of each
  and reads it (`src/Services/Receipts`,
  [ADR-354](backend-architecture/adr/ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md),
  [ADR-357](backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md),
  [ADR-366](backend-architecture/adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)).
- **Exchange**: products, prices and per-location stock read from the ERP a
  deployment names, through a connector behind a neutral protocol, with every
  record its owner refused kept for a person; and each packed sale sent back to
  the ERP with its later status, a refused one resent or closed by a person, who
  is alerted to figures that stop, a sale unsent or refused, and refusals rising
  (`src/Services/Exchange`,
  [ADR-367](backend-architecture/adr/ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md),
  [ADR-368](backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md),
  [ADR-370](backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).
- **Web BFF**: the buyer's order view and its live stream, the checkout quote,
  saved addresses and image upload (`src/BFF/Web.Bff`).

## Shopping

- Browsing, searching, sorting and narrowing the catalogue by category without
  signing in, with suggestions as the shopper types
  ([`ProductEndpoints`](../src/Services/Catalog/Catalog.Api/Endpoints/ProductEndpoints.cs),
  [ADR-073](backend-architecture/adr/ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md),
  [ADR-306](backend-architecture/adr/ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md),
  [ADR-312](backend-architecture/adr/ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md)).
- A cart Ordering keeps and prices as it would the order, for a signed-in
  customer and for a visitor, whose cart is folded in at sign-in; an order is
  placed from it by naming its version, and a cart nobody changes expires
  ([`CartEndpoints`](../src/Services/Ordering/Ordering.Api/Endpoints/CartEndpoints.cs),
  [ADR-349](backend-architecture/adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md),
  [ADR-350](backend-architecture/adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md),
  [Appendix E.6.17](backend-architecture/appendix-e-reference-domain.md#e617-the-cart)).
- A quote before the order: the server prices the basket, never the client,
  Ordering's quote adds a tip and the delivery charge and tax a deployment
  sets, and an order costing more than the quote it names is refused
  ([`CheckoutEndpoints`](../src/BFF/Web.Bff/Endpoints/CheckoutEndpoints.cs),
  [ADR-345](backend-architecture/adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md),
  [ADR-337](backend-architecture/adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)).
- What a customer buys regularly and when it is likely to run out, from their
  own orders, with one request that puts what is running out in their cart and
  a switch that deletes it and keeps none
  ([`RegularPurchaseEndpoints`](../src/Services/Ordering/Ordering.Api/Endpoints/RegularPurchaseEndpoints.cs),
  [ADR-353](backend-architecture/adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)).
- Sharing a cart by a link that needs no sign-in and expires: the recipient
  takes a copy priced for them, and returns it edited for the sender to apply or
  ignore each difference
  ([`SharedCartEndpoints`](../src/Services/Ordering/Ordering.Api/Endpoints/SharedCartEndpoints.cs),
  [ADR-355](backend-architecture/adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)).
- Order history, an order's detail with what its total is made of, and a live
  event stream that ends at delivery
  ([`OrderEventStream`](../src/BFF/Web.Bff/Orders/OrderEventStream.cs),
  [ADR-051](backend-architecture/adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md),
  [ADR-341](backend-architecture/adr/ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md)).
- Cancelling an order, with its stock released and its payment voided or
  refunded as the order's state requires
  ([`OrderEndpoints`](../src/Services/Ordering/Ordering.Api/Endpoints/OrderEndpoints.cs),
  [Appendix E.5.3](backend-architecture/appendix-e-reference-domain.md#e53-the-fulfilment-saga)).
- A payment that waits on the customer: the order's detail carries the action
  the provider asks for
  ([ADR-235](backend-architecture/adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md),
  [ADR-248](backend-architecture/adr/ADR-248-a-payment-that-waits-on-its-customer-is-published-and-the-buyers-order-detail-carries-what-it-asks.md)).
- A say in what a packer may substitute, and an answer to a proposed change
  before it expires
  ([ADR-334](backend-architecture/adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md),
  [ADR-335](backend-architecture/adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)).
- A second payment for a change that comes to more than the amount held, asked
  for once the customer agrees to it; off by default
  ([ADR-379](backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)).
- An answer to a higher price on an order not paid for in time, and a lower one
  taken without a question; the order is then paid by a new payment, once the
  first has ended. Off by default, with the price hold
  ([ADR-420](backend-architecture/adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md),
  [ADR-428](backend-architecture/adr/ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)).
- An address book with delivery details
  ([`SavedAddressEndpoints`](../src/BFF/Web.Bff/Endpoints/SavedAddressEndpoints.cs),
  [ADR-272](backend-architecture/adr/ADR-272-a-customer-keeps-several-saved-addresses-each-with-its-delivery-details-2504-amending-adr-107.md)).
- Notices by mail, push and SMS on the topics `ConsentVocabulary` names, the
  order events and a reminder, off until asked for, that something bought
  regularly is running out, with a preference per topic and channel and push
  devices registered per installation and signed out all at once. Push and SMS wait for a deployment to
  name a provider
  ([`PreferenceEndpoints`](../src/BFF/Web.Bff/Endpoints/PreferenceEndpoints.cs),
  [`DeviceEndpoints`](../src/BFF/Web.Bff/Endpoints/DeviceEndpoints.cs),
  [ADR-120](backend-architecture/adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md),
  [ADR-270](backend-architecture/adr/ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md),
  [ADR-364](backend-architecture/adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)).
- An AI assistant for a signed-in customer, whose answers stream back. The
  host's own tools, each from a `CustomerToolSource`, only read: one searches the
  products on sale, and one shows the customer a priced proposal for their cart, which
  changes only by the customer's own request
  ([ADR-351](backend-architecture/adr/ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)).
  Asked, it also says what the customer buys regularly and is running out of
  ([ADR-365](backend-architecture/adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)).
  A deployment may let the customer scan their fridge with a camera: each frame
  is answered with the products found so far, the regular ones not seen and
  where to point next. No photo is stored, and it is off by default
  ([ADR-369](backend-architecture/adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)).
  A client may add tools it runs itself and declares read-only. Email
  addresses, international phone numbers and card numbers are redacted before
  the provider sees the text. It is off until a provider is configured
  ([`CustomerToolSource`](../src/BFF/Web.Bff/Assistant/CustomerToolSource.cs),
  [ADR-151](backend-architecture/adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md),
  [ADR-153](backend-architecture/adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).

## Selling

- A product from draft to publication to a withdrawal that is final, and the
  seller's own list of them
  ([`ProductEndpoints`](../src/Services/Catalog/Catalog.Api/Endpoints/ProductEndpoints.cs),
  [ADR-074](backend-architecture/adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
  [ADR-293](backend-architecture/adr/ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)).
- Products sold by the piece, by weight or by volume, with attributes, a price
  per kilogram or litre and a shelf-life margin
  ([ADR-268](backend-architecture/adr/ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md),
  [ADR-295](backend-architecture/adr/ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md),
  [ADR-299](backend-architecture/adr/ADR-299-a-products-sale-margin-is-shorter-than-its-stated-shelf-life-and-both-writes-refuse-one-that-is-not-2604-amending-adr-295.md)).
- Direct image upload: the BFF signs a short-lived URL, the client sends the
  image straight to the object store, and Catalog attaches it
  ([`ProductImages/`](../src/BFF/Web.Bff/ProductImages/),
  [ADR-106](backend-architecture/adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md),
  [ADR-300](backend-architecture/adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)).
- Suspension by either of two sides, the seller and the operator, each lifting
  only its own
  ([ADR-291](backend-architecture/adr/ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md),
  [ADR-301](backend-architecture/adr/ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)).
- One category tree, which the operator grows and every seller places products
  in
  ([`CategoryEndpoints`](../src/Services/Catalog/Catalog.Api/Endpoints/CategoryEndpoints.cs),
  [ADR-298](backend-architecture/adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)).
- Products bound to an external system's identifiers, whose price no hand edit
  moves
  ([ADR-283](backend-architecture/adr/ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).

## Fulfilment, stock and payments

- A saga that takes an order across stock, payment and despatch, and
  compensates when a step fails
  ([Appendix E.5.3](backend-architecture/appendix-e-reference-domain.md#e53-the-fulfilment-saga)).
- A packing workspace where staff claim an order, amend it and mark it packed;
  the packing step is off by default
  ([Appendix E.6.16](backend-architecture/appendix-e-reference-domain.md#e616-the-packing-workspace),
  [ADR-314](backend-architecture/adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md),
  [ADR-330](backend-architecture/adr/ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)).
- A picking service, the platform's or an adopter's own, that amends, packs or
  ends an order through a queue of its own
  ([ADR-338](backend-architecture/adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md),
  [ADR-394](backend-architecture/adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)).
- Payment notifications authenticated by their channel and applied once
  ([ADR-234](backend-architecture/adr/ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md),
  [ADR-241](backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
- Parcels handed to a carrier over a neutral protocol, and its tracking
  recorded through to delivery
  ([`src/Services/Shipping/`](../src/Services/Shipping/),
  [ADR-275](backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).
- An external service that prices delivery and discounts in place of the
  built-in rule, and holds a code that may be used once for the order that
  takes it, off by default
  ([ADR-347](backend-architecture/adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md),
  [ADR-352](backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

## Operators

- A staff list of every customer's orders, filtered by status, date and
  whether an order waits for review
  ([ADR-274](backend-architecture/adr/ADR-274-staff-list-orders-behind-a-permission-of-their-own-and-a-buyer-shows-only-under-a-second-2507.md)).
- Refunds, whole or in part, each with an identity and a lifecycle of its own
  ([ADR-258](backend-architecture/adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
- Stock locations: created, ranked, enabled and given a stock source, with
  import from an external system, and a reservation released or reinstated
  ([`Inventory.Api/Endpoints/`](../src/Services/Inventory/Inventory.Api/Endpoints/),
  [ADR-317](backend-architecture/adr/ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md),
  [ADR-321](backend-architecture/adr/ADR-321-a-location-is-enabled-and-disabled-its-stock-source-changes-only-while-nothing-there-is-open-2497.md),
  [ADR-332](backend-architecture/adr/ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)).
- Switching a part off without a deploy: a message endpoint, a worker loop or
  a gateway route, from a file that reloads, for the services whose absence
  the platform tolerates. A switched route answers at the edge
  ([ADR-104](backend-architecture/adr/ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md),
  [ADR-113](backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md),
  [ADR-116](backend-architecture/adr/ADR-116-a-gateway-route-to-a-service-an-operator-may-stop-is-switched-off-in-its-configuration-and-answers-503-at-the-edge-955.md),
  [ADR-119](backend-architecture/adr/ADR-119-an-operator-switches-a-gateway-route-from-a-file-that-reloads-and-the-gateway-chart-renders-it-1022.md)).
- Game days: one command causes an alert on the local stack, checks that it
  fires and runs its runbook's first step
  ([`tools/game-day/`](../tools/game-day/README.md)).
- Dead letters inspected, replayed or discarded, and the BFF's order view
  rebuilt from the publishers' outboxes, as far back as those reach
  ([`tools/dead-letters/`](../tools/dead-letters/README.md),
  [`tools/bff-replay/`](../tools/bff-replay/README.md)).
- An SLO run that holds the platform to its starting targets, and a stress run
  that finds which part gives out first
  ([`deploy/observability/`](../deploy/observability/README.md),
  [§13.7](backend-architecture/13-observability.md#137-starting-slos)).

## Privacy

- Erasure across every holder: a privacy officer raises a request, or a
  signed-in customer raises their own, each holder erases its own rows and
  reports back, a request can be reissued or its holders amended, and the
  request is kept as the record
  ([`src/Services/Privacy/`](../src/Services/Privacy/),
  [Appendix E.6.9](backend-architecture/appendix-e-reference-domain.md#e69-personal-data-erasure)).
- A map of where personal data lives ([`personal-data.md`](personal-data.md)),
  and a procedure for an incident that opens on the reporting clock
  ([`personal-data-incident.md`](personal-data-incident.md)).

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
  ([ADR-263](backend-architecture/adr/ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)),
  and the assistant's core and its provider adapter as two more
  ([ADR-149](backend-architecture/adr/ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md)).

## Messaging

- Asynchronous by default, with a transactional outbox, an inbox for
  idempotent consumers and contracts versioned by namespace
  ([§9](backend-architecture/09-messaging.md),
  [ADR-002](backend-architecture/adr/ADR-002-async-messaging-as-the-default.md),
  [ADR-012](backend-architecture/adr/ADR-012-contracts-versioned-by-namespace.md)).
- Sagas whose timeouts the broker schedules
  ([ADR-021](backend-architecture/adr/ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)).
- A broker account per service, and one for a service outside the platform,
  whose grant says what it consumes and publishes
  ([ADR-036](backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md),
  [ADR-278](backend-architecture/adr/ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)).

## Edge, identity and security

- A YARP gateway with rate limiting, correlation, problem details and security
  headers, and room for a deployment's own routes
  ([§10](backend-architecture/10-api-gateway.md),
  [ADR-008](backend-architecture/adr/ADR-008-yarp-as-the-gateway.md),
  [ADR-280](backend-architecture/adr/ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)).
- Keycloak as the identity provider, and permission-based authorisation that
  denies by default. Sign-in by telephone and a one-time code waits for a
  deployment to name an SMS provider and put the authenticator in its own
  Keycloak image
  ([§11](backend-architecture/11-identity-authorization.md),
  [ADR-009](backend-architecture/adr/ADR-009-keycloak-not-a-hand-built-identity-service.md),
  [ADR-303](backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)).
- Secrets handled as [`secrets.md`](secrets.md) says, and personal data as
  [`personal-data.md`](personal-data.md) says.

## Observability

- OpenTelemetry traces, domain metrics, structured logs, health checks,
  alerts, SLOs and a runbook for every alert
  ([§13](backend-architecture/13-observability.md), [`runbooks/`](runbooks/README.md)).
- Dashboards for the golden signals, the outbox and one request's
  correlation id, shipped with the alert rules as an image
  ([ADR-279](backend-architecture/adr/ADR-279-the-alert-rules-and-dashboards-are-an-image-under-the-building-blocks-version-2525-amending-adr-263.md)).

## Testing

- Test-first, with Testcontainers rather than in-memory providers, saga and
  contract tests, and a journey test across the services
  ([§12](backend-architecture/12-test-strategy.md),
  [ADR-010](backend-architecture/adr/ADR-010-testcontainers-not-in-memory-providers.md),
  [ADR-093](backend-architecture/adr/ADR-093-the-journey-test-walks-one-order-across-the-services-and-asserts-that-they-converge.md)).
- Payment, carrier and SMS conformance suites a provider adapter is held to,
  published as images
  ([ADR-259](backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md),
  [ADR-275](backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md),
  [ADR-285](backend-architecture/adr/ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)).

## Running and delivering it

- A Compose stack for local development with stand-ins for the third parties,
  and a script that walks one order through it
  ([`deploy/compose/`](../deploy/compose/README.md),
  [§14](backend-architecture/14-local-development.md),
  [ADR-011](backend-architecture/adr/ADR-011-compose-baseline-aspire-optional.md)).
- A composite host that runs every host in one process
  ([ADR-226](backend-architecture/adr/ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
- CI, and images signed and published with an SBOM
  ([§15](backend-architecture/15-cicd-deployment.md),
  [ADR-109](backend-architecture/adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)).
- A Helm chart per deployable and an umbrella, rendered and checked in CI. Every
  deployable's is installed daily on a throwaway cluster, where an order is
  walked, the network policies are tried and the databases are restored
  ([`deploy/helm/`](../deploy/helm/README.md),
  [`tools/cluster/`](../tools/cluster/README.md)).
- A canary release: its plan is data and its decision a tested function, and one
  service is rolled by it daily on a throwaway cluster. No environment uses it yet
  ([`deploy/canary/`](../deploy/canary/README.md),
  [ADR-022](backend-architecture/adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)).

## Adopting it

- A scaffold that renders a service from a template and wires it in, and its
  inverse that takes out any service, the template's own included, and the
  shared tests that need it, after which the scaffold still renders
  ([ADR-446](backend-architecture/adr/ADR-446-removing-catalog-leaves-the-scaffold-its-template-3032-amending-adr-439-and-adr-443.md)); what CI proves of that is
  [ADR-439](backend-architecture/adr/ADR-439-remove-service-cuts-the-shared-test-projects-and-ci-removes-each-service-3032-amending-adr-102.md)'s
  ([`tools/new-service/`](../tools/new-service/README.md),
  [`tools/remove-service/`](../tools/remove-service/README.md)).
- One command that renames the product and the package prefix in a fresh clone,
  and a check that no old name is left
  ([`tools/rename-product/`](../tools/rename-product/README.md),
  [ADR-445](backend-architecture/adr/ADR-445-a-clone-is-renamed-by-one-command-and-a-list-says-what-keeps-the-old-name-3033.md)).
- Neutral protocols for the payment provider, the carrier, the SMS provider
  and the pricing service, each with a simulator
  ([`protocols/`](protocols/README.md)).
- The other tools under `tools/`, argued in [`repo-map.md`](repo-map.md).

## Working on it with an AI agent

- From an issue to a merged pull request by `/ship`, and a backlog drained the
  same way by `/dispatch` ([`.claude/commands/`](../.claude/commands/)).
- Audits: bug, security and mutation sweeps that file what they find, and
  `/validate-blueprint` over the specification
  ([`docs/commands/`](commands/)).
- Guard rails: hooks that refuse unsafe git and edit forms, and a gate that
  holds a pull request to the change class and touch set it declares
  ([`.claude/hooks/`](../.claude/hooks/),
  [`change-locality.md`](change-locality.md)).
