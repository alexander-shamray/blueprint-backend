# Appendix E — The reference domain

This appendix owns every fact about the reference domain that a chapter no
longer states: the services and what each is, their contracts, queues, ports,
realms, Compose units and CI filters where no other file holds them, and the
worked examples. A chapter states a rule abstractly and cites a section here
by link, never a value; an adopter replaces this appendix wholesale
([ADR-096](adr/ADR-096-a-chapter-names-a-reference-service-only-as-evidence.md),
[ADR-062](adr/ADR-062-the-domain-is-a-reference-implementation.md)).
The [domain-name gate](../../.github/domain-name-gate/README.md) fails a chapter
block that names a service without ADR-096's marker.

Each section below is a skeleton, one per chapter pass, so that a pass fills
the section it cites, replacing its "Filled by" line, and creates none.

## E.1 §2 and §3: the service roster and the context map

This section holds what [§2](02-architecture-at-a-glance.md) and
[§3](03-bounded-contexts.md) no longer state about the reference domain's
services. [§3.2](03-bounded-contexts.md)'s table of what each service owns,
publishes, consumes and accepts is [E.1.1](#e11-32-the-service-responsibilities-table)'s.

**The one-word example (§3.1).** "Product" in Catalog is a rich marketing
object with descriptions, images and categories. "Product" in Inventory is a
SKU and a number. These are not the same concept and must not share a class.

**The context map (§3.1).** One node per context with its type, one edge per
message.

```mermaid
graph LR
    CAT[Catalog<br/><i>Supplier</i>]
    ORD[Ordering<br/><i>Core domain</i>]
    INV[Inventory<br/><i>Supplier</i>]
    PAY[Payments<br/><i>ACL over PSP</i>]
    SHP[Shipping<br/><i>ACL over carrier</i>]
    NOT[Notifications<br/><i>Generic</i>]
    REC[Receipts<br/><i>Supporting</i>]
    EXC[Exchange<br/><i>ACL over ERP</i>]

    CAT -->|product + price events| ORD
    ORD -->|ReserveStock<br/>ReleaseStock| INV
    INV -->|StockReserved / Failed<br/>StockReleased<br/>StockMoveFailed| ORD
    ORD -->|AuthorisePayment<br/>EndPaymentAttempt<br/>OrderPlaced| PAY
    PAY -->|PaymentAuthorised / Declined<br/>PaymentAttemptEnded<br/>PaymentCaptured| ORD
    ORD -->|OrderConfirmed<br/>OrderPacked<br/>OrderCancelled| SHP
    SHP -->|ShipmentDispatched| ORD
    ORD -->|order events<br/>RegularPurchasesRunningOut| NOT
    PAY -->|payment events| NOT
    INV -->|StockLevelChanged| CAT
    SHP -->|shipment events| NOT
    ORD -->|OrderPacked<br/>OrderCancelled| REC
    PAY -->|PaymentCaptured<br/>PaymentRefunded| REC
    REC -->|ReceiptFailed| ORD
    REC -->|ReceiptIssued| NOT
    ORD -->|OrderPacked<br/>OrderCancelled| EXC
    SHP -->|ShipmentDelivered| EXC
```

**Each context's type and why it is separate (§3.1).**

| Context | Type | Why it is separate |
|---|---|---|
| **Ordering** | Core domain | This is where the business logic actually lives. Invest here. |
| **Catalog** | Supporting | Different read/write ratio (1000:1), different scaling, different team cadence. |
| **Inventory** | Supporting | Different consistency requirements — stock is the one place contention is real. |
| **Payments** | Supporting | Isolates a volatile third-party API behind an anti-corruption layer. Compliance boundary. |
| **Shipping** | Supporting | Isolates the carrier's API behind an anti-corruption layer, `ICarrierGateway`: a carrier's change lands in the connector that serves the neutral protocol, on the carrier's schedule, and never in the domain (ADR-275). |
| **Notifications** | Generic | Not a differentiator. Would be replaced by an off-the-shelf product without regret. |
| **Receipts** | Supporting | A fiscal receipt is made of Ordering's lines and Payments' money, and neither owns it ([ADR-354](adr/ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)). |
| **Exchange** | Supporting | Isolates a deployment's ERP behind an anti-corruption layer, `IErpConnector`: each owner keeps an import any caller could use, and one service keeps the cursors and the refusals ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)). |

**What the map leaves out (§3.1).**

- The saga has a fourth round trip the map does not draw, because both of its
  ends are Ordering: `ConfirmOrder` out to the aggregate and `OrderConfirmed`
  back. A held price adds more of the same kind: `CheckHeldPrices`, `RepriceOrder`
  and `ExpirePriceWait` out, and the order's answer to each back.
  Each is asynchronous on exactly the terms of the edges drawn, and the
  Consumes cell of §3.2's table records it.
- ADR-052's reads are of another kind and are undrawn because the map draws
  messages: a Shipping worker reads a delivery address from Ordering over
  gRPC, and a Notifications worker reads a mailbox from Keycloak's admin API,
  each off every request path
  ([ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)).
- Exchange has no edge to Catalog or Inventory for the same reason: it calls
  their imports over HTTP, from a worker
  ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).

**The container view (§2.2).** A node per service; the chapter draws the
same picture with a node per kind of service.

```mermaid
graph TB
    subgraph Edge
        GW[API Gateway<br/>YARP]
        BFF[Web BFF<br/>aggregation and the order projection]
        IDP[Keycloak<br/>OIDC provider]
    end

    subgraph Services
        CAT[Catalog API]
        ORD[Ordering API]
        INV[Inventory API]
        PAY[Payments API]
        SHP[Shipping worker]
        NOT[Notifications worker]
        NAPI[Notifications API]
        PRV[Privacy API]
        REC[Receipts API]
        EXC[Exchange API]
    end

    subgraph Data
        SQL[(SQL Server<br/>database per service)]
        RC[(Redis cache<br/>allkeys-lru)]
        RK[(Redis coordination<br/>noeviction)]
        MQ[[RabbitMQ]]
    end

    subgraph Telemetry
        OTEL[OTel Collector]
        GRAF[Grafana / Tempo / Prometheus]
    end

    subgraph External
        PSP[Payment provider]
        CAR[Shipping carrier]
        FIS[Fiscal channel]
        ERP[ERP connector]
    end

    GW --> CAT
    GW --> ORD
    GW --> INV
    GW --> PAY
    GW --> PRV
    GW --> REC
    GW --> EXC
    GW --> BFF

    BFF -->|gRPC, pricing| CAT
    BFF -->|gRPC, device registration| NAPI
    BFF -->|gRPC, stock availability| INV
    BFF -->|gRPC, regular purchases| ORD

    SHP -->|gRPC, the address read| ORD
    SHP -.->|client credentials| IDP
    NOT -->|HTTPS, the contact read| IDP
    NOT -.->|client credentials| IDP

    PAY -->|HTTPS, authorise and void| PSP
    SHP -->|HTTPS, book and cancel| CAR
    REC -->|HTTPS, issue a receipt| FIS
    EXC -->|HTTPS, products, prices, stock and sales| ERP
    EXC -->|HTTP, the imports| CAT
    EXC -->|HTTP, the imports| INV
    EXC -.->|client credentials| IDP

    GW -.->|validate| IDP
    BFF -.->|client credentials| IDP
    CAT -.-> IDP
    ORD -.-> IDP
    INV -.-> IDP
    PAY -.-> IDP
    PRV -.-> IDP
    NAPI -.-> IDP
    REC -.-> IDP
    EXC -.-> IDP

    CAT --> SQL
    ORD --> SQL
    INV --> SQL
    PAY --> SQL
    SHP --> SQL
    NOT --> SQL
    NAPI --> SQL
    PRV --> SQL
    REC --> SQL
    EXC --> SQL
    BFF --> SQL

    CAT --> RC
    ORD --> RC
    INV --> RC
    CAT --> RK
    ORD --> RK
    INV --> RK
    PRV --> RK

    CAT <--> MQ
    ORD <--> MQ
    INV <--> MQ
    PAY <--> MQ
    SHP <--> MQ
    NOT <--> MQ
    PRV <--> MQ
    REC <--> MQ
    MQ --> EXC
    MQ --> BFF

    CAT --> OTEL
    ORD --> OTEL
    INV --> OTEL
    PAY --> OTEL
    SHP --> OTEL
    NOT --> OTEL
    NAPI --> OTEL
    PRV --> OTEL
    REC --> OTEL
    EXC --> OTEL
    GW  --> OTEL
    BFF --> OTEL
    OTEL --> GRAF
```

**Which services reach neither Redis instance (§2.2).** Payments, Shipping,
Notifications, Receipts and Exchange reach neither: none caches anything, and
none has an HTTP write command that takes one of §8.5's keys. Payments' refund
is keyed by the refund id its caller sends
([ADR-258](adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
Payments' idempotency is the payment provider's key and its own rows, Shipping's
is the lease its workers take in SQL, and Notifications' and Receipts' is §9.5's
inbox and the unique key on their records, to which Receipts adds a lease and
the fiscal channel's key for each receipt it asks for
([ADR-357](adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
Exchange's three writes converge: one asks for a read of everything, which every
import takes as it stood, and two act on a refused document, which a repeat
finds dealt with. Its workers hold their leases in SQL
([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md),
[ADR-370](adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).

Privacy is the fourth that reaches Redis, and only the coordination
instance: its reissue endpoint is an HTTP write command, so §8.5's key
belongs there, and it caches nothing. The host still registers both
connections and probes both in readiness, because `AddRedisConnections` reads
both (§8.2), so the cache instance is registered and carries nothing, and has
no edge. Its erasure locks are SQL application locks (`sp_getapplock`), not
Redis ones; E.6.2 owns their refusal.

**The external parties (§2.1).** The context view's carrier is the Shipping
service's, and its label there reads "Shipping carrier"; the chapter says
"Delivery carrier". Its platform node reads "Domain services + BFF"; the
container view above is the one that draws each of them.

### E.1.1 §3.2: the service responsibilities table

[§3.2](03-bounded-contexts.md) states the rule: each service is described
by what it owns, publishes, consumes and accepts, and the table closes in
both directions.
This table is the reference domain's, and the
[messaging gate](../../.github/messaging-gate/README.md) reads it here and
holds every row to what its host's code publishes, consumes and accepts.

| Service | Owns | Publishes (events) | Consumes (events) | Accepts (commands) |
|---|---|---|---|---|
| **Catalog** | Product, its Price | `ProductPublished`, `PriceChanged`, `ProductDiscontinued`, `ProductIdentifiersChanged`, `ProductSuspended`, `ProductResumed`, `ProductRenamed` | `StockLevelChanged` | — |
| **Ordering** | Order, OrderLine, the fulfilment saga, a customer's cart ([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)) and a visitor's ([ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)), what customers share of their carts and return ([ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)), and what a customer buys regularly ([ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)) | `OrderPlaced`, `OrderConfirmed`, `OrderPacked`, `OrderAmended`, `OrderAmendmentProposed`, `OrderAmendmentAccepted`, `OrderAmendmentClosed`, `OrderRepriced`, `OrderPriceHoldExtended`, `OrderPricesMoved`, `OrderPriceProposed`, `OrderPriceProposalClosed`, `OrderCancelled`, `RegularPurchasesRunningOut` | `OrderPlaced` (its own — the saga starts on it), `OrderCancelled` (its own — the saga stops on it), `OrderConfirmed` (its own — the saga waits on it), `OrderPriceHoldExtended`, `OrderPricesMoved`, `OrderPriceProposed` and `OrderRepriced` (its own — what the saga hears of a held price), `ProductPublished`, `PriceChanged`, `ProductDiscontinued`, `ProductIdentifiersChanged`, `ProductSuspended`, `ProductResumed`, `ProductRenamed`, `StockReserved`, `StockReservationFailed`, `StockReleased`, `StockMoveFailed`, `PaymentAuthorised`, `PaymentDeclined`, `PaymentAttemptEnded`, `SupplementaryPaymentAuthorised`, `SupplementaryPaymentDeclined`, `PaymentReportedAfterCancellation`, `PaymentCaptured`, `PaymentCaptureFailed`, `PaymentRefundFailed`, `ReceiptFailed`, `ShipmentDispatched`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | `CancelOrder`, `ConfirmOrder`, `MarkOrderShipped`, `MarkOrderPacked`, `AmendOrder`, `CancelUnfilledOrder`, `FlagOrderForReview`, `CheckHeldPrices`, `RepriceOrder`, `ExpirePriceWait` |
| **Inventory** | StockItem ([ADR-318](adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)), Reservation, Location ([ADR-317](adr/ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md)) | `StockReserved`, `StockReservationFailed`, `StockReleased`, `StockMoveFailed`, `StockLevelChanged` | `OrderAmended`, `OrderCancelled`, `ShipmentDispatched` | `ReserveStock`, `ReleaseStock` |
| **Payments** | PaymentIntent, Refund | `PaymentAuthorised`, `PaymentDeclined`, `PaymentActionRequired`, `PaymentCaptured`, `PaymentCaptureFailed`, `PaymentRefunded`, `PaymentRefundFailed`, `PaymentReportedAfterCancellation`, `PaymentAttemptEnded`, `SupplementaryPaymentAuthorised`, `SupplementaryPaymentDeclined` | `OrderPlaced`, `OrderRepriced`, `OrderAmended`, `OrderAmendmentAccepted`, `OrderAmendmentClosed`, `OrderCancelled`, `ShipmentDispatched`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | `AuthorisePayment`, `EndPaymentAttempt`, `AuthoriseSupplementaryPayment`, `CapturePayment`, `RefundPayment` |
| **Shipping** | Shipment, TrackingEvent | `ShipmentDispatched`, `ShipmentDelivered` | `OrderConfirmed`, `OrderPacked`, `OrderCancelled`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | — |
| **Notifications** | NotificationLog and its push deliveries, the device rows, the consent journal ([ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)) | — | `OrderPlaced`, `OrderConfirmed`, `OrderAmendmentProposed`, `OrderPriceProposed`, `OrderRepriced`, `OrderPacked`, `OrderCancelled`, `PaymentDeclined`, `PaymentRefunded`, `ShipmentDispatched`, `ShipmentDelivered`, `RegularPurchasesRunningOut`, `ReceiptIssued`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | — |
| **Privacy** | ErasureRequest | `PersonalDataDeleteRequested`, `WorkerPersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | — | `PersonalDataDeleteCompleted` |
| **Receipts** | Its copy of an order as packed and paid, and Receipt, one row for each that is due ([ADR-354](adr/ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)) | `ReceiptIssued`, `ReceiptFailed` | `OrderPacked`, `OrderCancelled`, `PaymentCaptured`, `PaymentRefunded`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | — |
| **Exchange** | ImportFlow, how far each flow has been read; the refusals that stand; which product each external identifier names ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)); SaleOrder, an order as packed with a document for each location the ERP counts ([ADR-370](adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)) | — | `OrderPacked`, `OrderCancelled`, `ShipmentDelivered` | — |
| **Web.Bff** — a host, not a service ([§4.1](04-solution-structure.md)) | The buyer's order projection, a read model of other services' facts ([ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)), and a customer's saved addresses, the one fact it owns ([ADR-107](adr/ADR-107-the-bff-keeps-a-customers-saved-delivery-address-and-an-erasure-deletes-it-473.md)) | — | `OrderPlaced`, `OrderConfirmed`, `OrderAmended`, `OrderAmendmentProposed`, `OrderAmendmentAccepted`, `OrderAmendmentClosed`, `OrderRepriced`, `OrderPriceHoldExtended`, `OrderPriceProposed`, `OrderPriceProposalClosed`, `OrderPacked`, `OrderCancelled`, `PaymentAuthorised`, `PaymentActionRequired`, `PaymentCaptured`, `PaymentRefunded`, `ShipmentDispatched`, `ShipmentDelivered`, `ReceiptIssued`, `ProductPublished`, `ProductRenamed`, `PersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | — |

## E.2 §4: the solution tree and the scaffold

This section holds what [§4](04-solution-structure.md) no longer states: the
services that have each host shape, the worked samples of its gates and its
composition root, and the cases it compares a rule against. The chapter owns
the rules; each sample below is one service's, in the reference domain, and
an adopter replaces it with their own.

### E.2.1 The services and their host shapes

`src/Services/` is the roster, one directory per service, and
`deploy/compose/` holds each service's Compose unit; this table adds only
what neither says, which host shape each service has. Each service's tests
are `<Service>.Domain.Tests`, `<Service>.Application.Tests` and
`<Service>.Api.Tests` (`<Service>.Worker.Tests` for a worker, both for a
service with both hosts, and no `<Service>.Domain.Tests` for a service with
no Domain project), with a `<Service>.TestSupport`, under `tests/`.

| Service | Host shape | Projects under `src/Services/<Service>/` |
|---|---|---|
| Catalog | API host | Domain, Application, Infrastructure, Migrator, Api |
| Ordering | API host | Domain, Application, Infrastructure, Migrator, Api |
| Inventory | API host | Domain, Application, Infrastructure, Migrator, Api |
| Payments | API host and worker | Domain, Application, Infrastructure, Migrator, Api, Worker |
| Privacy | API host | Domain, Application, Infrastructure, Migrator, Api |
| Receipts | API host | Domain, Application, Infrastructure, Migrator, Api |
| Exchange | API host | Domain, Application, Infrastructure, Migrator, Api |
| Shipping | worker | Domain, Application, Infrastructure, Migrator, Worker |
| Notifications | worker and API host, no Domain | Application, Infrastructure, Migrator, Worker, Api |

Ordering's tree is the one §4.1 draws generically: its Application project
holds a `DependencyInjection.cs` with `AddOrderingApplication()`, its
Infrastructure project one with `AddOrderingInfrastructure(config)`, and
`Ordering.Api/Program.cs` is its only composition root.

Shipping and Notifications expose no public API but still own schemas:
`Shipment` and `TrackingEvent`, and `NotificationLog`, respectively
([§3.2](03-bounded-contexts.md)). Notifications' API host shares the worker's
database and migrator and serves ADR-117's device registration and ADR-120's
preferences, which are the BFF's alone to call, on a port no gateway route
reaches
([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)).
`tools/new-service` refuses Shipping without `--worker` and Notifications
without `--pure-consumer`, so that it renders Shipping only in the shape §4.1
gives it and Notifications only as the render its tree was built on: a pure
consumer, beside which the API host was added in a shape the scaffold has no
mode for.

### E.2.2 The domain gate

Ordering's, in `tests/Ordering.Domain.Tests/ArchitectureTests.cs`, enforces
§4.2's `*.Domain` row as an exact allow-list:

```csharp
    [Fact]
    public void Domain_references_only_common_domain_and_the_framework()
    {
        // An exact allow-list, as §4.2's table is: a System.* prefix would pass System.Data.SqlClient.
        // System.Collections is the records' generated equality; System.Linq is the value objects'
        // letter scans and Order's Aggregate over its lines.
        string[] allowed = ["Common.Domain", "System.Runtime", "System.Collections", "System.Linq"];

        IEnumerable<string> referenced = typeof(Order).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name!);

        referenced.ShouldAllBe(name => allowed.Contains(name));
    }
```

### E.2.3 The composition-root gate

Ordering's, in `tests/Ordering.Api.Tests/ArchitectureTests.cs`, judges the
assembly whole and subtracts the root from the failures afterwards, where
full names are available to subtract it by and there is no candidate set to
be narrow:

```csharp
    private static readonly string[] Forbidden =
    [
        "Ordering.Infrastructure",
        "Microsoft.EntityFrameworkCore",
        "MassTransit",
        "StackExchange.Redis"
    ];

    /// <summary>Program or its global-namespace generated helpers, the one exemption §4.2 grants.</summary>
    private static bool IsCompositionRoot(string fullName) =>
        fullName == "Program" || (!fullName.Contains('.') && fullName.StartsWith('<'));

    [Fact]
    public void Nothing_but_the_composition_root_depends_on_infrastructure()
    {
        // Every banned package, not the Infrastructure namespace alone: DbContext and the like arrive transitively.
        TestResult result = Types
            .InAssembly(typeof(Program).Assembly)
            .ShouldNot().HaveDependencyOnAny(Forbidden)
            .GetResult();

        string[] leaked = [.. (result.FailingTypeNames ?? []).Where(name => !IsCompositionRoot(name))];

        leaked.ShouldBeEmpty($"leaked: {string.Join(", ", leaked)}");
    }
```

### E.2.4 The MassTransit gate

Ordering's, in `tests/Ordering.Application.Tests/ArchitectureTests.cs`,
holds the boundary [§9.3](09-messaging.md) states in prose:

```csharp
    [Fact]
    public void Application_and_domain_do_not_reference_masstransit()
    {
        // §9.3's must-not list, whose one exemption is a saga's receive endpoint and its outbox (ADR-032).
        Assembly[] assemblies = [typeof(DependencyInjection).Assembly, typeof(Order).Assembly];
        foreach (Assembly assembly in assemblies)
        {
            Types
                .InAssembly(assembly)
                .ShouldNot().HaveDependencyOn("MassTransit")
                .GetResult().IsSuccessful
                .ShouldBeTrue(assembly.GetName().Name);
        }
    }
```

### E.2.5 The cross-service gate

Ordering's, in `tests/Ordering.Api.Tests/ArchitectureTests.cs`, is the list
of building blocks, the service's own projects read off the five
assemblies, and the helper its test calls once for each of them; the
excerpt leaves out the lines between the first two:

```csharp
    /// <summary>§4.2's building blocks by name, because Common.TestSupport is named like one and is not.</summary>
    private static readonly string[] BuildingBlocks =
    [
        "Common.Application", "Common.Contracts", "Common.Domain", "Common.Infrastructure",
        "Common.Infrastructure.Messaging", "Common.Web"
    ];

    /// <summary>The service's own projects by name, never its prefix, which Ordering.TestSupport shares.</summary>
    private static readonly string[] OwnProjects = [.. ServiceAssemblies.Select(assembly => assembly.GetName().Name!)];

    private static void ShouldStayInsideThisService(string subject, AssemblyName[] references)
    {
        string[] foreign =
        [
            .. references
                .Where(IsFirstParty)
                .Select(reference => reference.Name!)
                .Where(name => !BuildingBlocks.Contains(name) && !OwnProjects.Contains(name))
                .Order()
        ];

        foreign.ShouldBeEmpty($"{subject} reaches across a service boundary: {string.Join(", ", foreign)}");
    }
```

### E.2.6 The composition root

Ordering's three, each with the comments that name the line's owner.

`AddOrderingApplication`, in
`src/Services/Ordering/Ordering.Application/DependencyInjection.cs`:

```csharp
    public static IServiceCollection AddOrderingApplication(this IServiceCollection services)
    {
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);   // §6.2
        services.AddDispatcher();

        // Explicit rather than scanned, beside the dispatcher it serves, as E.2.6's sample has it (§7.5).
        services.AddDomainEventDispatcher();

        // §9.3's allow-list, explicit so that what this service publishes is a decision, not a scan's finding.
        services.AddScoped<IIntegrationEventMapper, OrderingIntegrationEventMapper>();

        // What an order costs, for the quote and the order alike, and the step its charges come from (ADR-345).
        services.AddScoped<OrderPricer>();
        services.AddScoped<CartPricer>();   // ADR-349
        services.AddScoped<RegularPurchaseProfiler>();   // ADR-353
        services.AddSingleton<IPricingStep, BuiltInPricing>();
        services.AddScoped<PricedOrderContext>();

        // The clock (§5.4) and the request histogram (§13.3), which LoggingBehavior injects.
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RequestMetrics>();

        // §13.3's business instruments; Infrastructure's projections are its only callers.
        services.AddSingleton<OrderMetrics>();

        // Registration order is pipeline order; idempotency sits inside validation and outside the transaction (§6.3).
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(IdempotencyBehavior<,>));
        // One command's own: outside the transaction, since it may wait on a third party, and inside the claim, so a
        // replay asks nobody (ADR-347).
        services.AddScoped<IPipelineBehavior<PlaceOrderCommand, Result<Guid>>, PlaceOrderPricing>();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>));

        // Scoped, as a command is; only open generics inject it, so a missing one fails the first command.
        services.AddScoped<IdempotencyContext>();

        // E.2.6's sample line, anchored on a validator: losing the last one fails the build, not silently.
        services.AddValidatorsFromAssemblyContaining<PlaceOrderValidator>();
        return services;
    }
```

Most comments name their line's owner, and three reasons live here alone.
`TimeProvider.System` is registered here so that Application's registration
stands on its own, rather than on whatever a host's other building blocks happen
to `TryAdd`. `AddDispatcher` and `AddDomainEventDispatcher` stand in for
`AddScoped` lines this assembly cannot write, because `Dispatcher`,
`DomainEventDispatcher` and `ProjectionRegistry` are internal to
`Common.Application` (§6.2, §7.5). And the mapper is not an open generic, so
§6.2's scan cannot find it; `DomainEventDispatcher` injects it, so a missing
line fails `ValidateOnBuild` rather than failing silently.

`AddOrderingInfrastructure`, in
`src/Services/Ordering/Ordering.Infrastructure/DependencyInjection.cs`:

```csharp
    public static IServiceCollection AddOrderingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ADR-079, before any connection below is opened.
        services.AddTransportSecurity();

        // §7.1's runtime identity, no DDL; EnableTransientRetry makes §6.3's CreateExecutionStrategy a real retry.
        services.AddDbContext<OrderingDbContext>(o =>
            o.UseSqlServer(
                configuration.GetConnectionString("Ordering"),
                sql => sql.EnableTransientRetry()));

        // §9.5's inbox filter names DbContext. One instance, not AddScoped<DbContext, OrderingDbContext>(), which
        // would commit the inbox row in a second context's own transaction.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<OrderingDbContext>());

        // Each layer scans itself (§6.2); scanning only Application would skip this layer's projections and mappers.
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();                     // §6.3
        services.AddScoped<IOrderRepository, OrderRepository>();             // §5.6
        services.AddScoped<ICartRepository, CartRepository>();               // ADR-349
        services.AddScoped<IVisitorCartRepository, VisitorCartRepository>(); // ADR-350
        services.AddScoped<ICartReader, SqlCartReader>();                    // §6.5
        services.AddScoped<ISharedCartRepository, SharedCartRepository>();   // ADR-355
        services.AddScoped<IReturnedCartRepository, ReturnedCartRepository>();      // ADR-355
        services.AddScoped<ISharedCartReader, SqlSharedCartReader>();        // §6.5
        services.AddScoped<IRegularPurchaseStore, SqlRegularPurchaseStore>();       // ADR-353
        services.AddScoped<IRegularPurchaseReader, SqlRegularPurchaseReader>();     // §6.5
        services.AddScoped<IRunningOutReminderRepository, RunningOutReminderRepository>();   // ADR-364
        services.AddScoped<IPersonalDataErasureRepository, PersonalDataErasureRepository>();   // §11.7
        services.AddSingleton<CustomerLockQueue>();                          // ADR-430
        services.AddScoped<IOrderPersonalDataStore, SqlOrderPersonalDataStore>();               // §11.7
        services.AddScoped<IErasureReporter, ErasureReporter>();                                // ADR-094

        // §6.4's price port, over the local projection, so the write transaction never waits on Catalog.
        services.AddScoped<IProductPriceReader, ProjectedPriceReader>();

        // §8.5's durable half, in EfUnitOfWork's transaction through the alias above. A missing line fails the
        // first command, not startup: ValidateOnBuild never constructs TransactionBehavior's open generic.
        services.AddScoped<IIdempotencyMarkerStore, EfIdempotencyMarkerStore>();

        // §7.5's two halves, scoped because the context is.
        services.AddScoped<IDomainEventCollector, EfDomainEventCollector>();
        services.AddScoped<IIntegrationEventPublisher, OutboxPublisher>();

        // Values, since the building blocks are every service's; one local, so no two tables name different schemas.
        const string schema = "ordering";
        services.AddSingleton(new OutboxTable(schema));
        services.AddSingleton(new InboxTable(schema));
        services.AddSingleton(new IdempotencyMarkerTable(schema));

        // §9.4's, §9.5's and §8.5's retention windows, registered rather than const so the service can change them.
        services.AddSingleton(new RetentionPolicy());

        // §9.4's persisted type names; the source is separate so a test host can add its own assembly.
        // The map is lazy, so MessageTypeMapValidator is what fails the host, not the first message, on a duplicate.
        services.AddSingleton(
            new MessageTypeSource(typeof(IIntegrationEvent).Assembly, typeof(Order).Assembly));
        services.AddSingleton(sp =>
        {
            MessageTypeSource source = sp.GetRequiredService<MessageTypeSource>();
            return new MessageTypeMap(source.Assemblies, source.Aliases, source.WrittenNames);
        });
        services.AddHostedService<MessageTypeMapValidator>();

        // §9.4's payload format. A value object on a domain event needs a converter here: most deserialise to
        // their default rather than failing, which §12.4's round trip catches.
        services.AddSingleton<JsonConverter, MoneyJsonConverter>();
        services.AddSingleton<JsonConverter, AddressJsonConverter>();
        services.AddSingleton<JsonConverter, PaymentReferenceJsonConverter>();
        services.AddSingleton<JsonConverter, TrackingNumberJsonConverter>();
        services.AddSingleton<OutboxJson>();

        // §13.3's messaging instruments.
        services.AddSingleton<MessagingMetrics>();

        // §13.6's outbox gauges. OutboxStats reads the runtime key's data plane (§7.1), and runs in gauge callbacks,
        // so it gets its own bounded connect timeout, which no query inherits.
        string metricsConnectionString =
            new SqlConnectionStringBuilder(configuration.GetConnectionString("Ordering"))
            {
                ConnectTimeout = OutboxStats.ConnectTimeoutSeconds
            }.ConnectionString;

        services.AddSingleton<IOutboxStats>(sp =>
            new OutboxStats(new SqlConnectionFactory(metricsConnectionString), sp.GetRequiredService<OutboxTable>()));
        services.AddSingleton(new OutboxMeter("Ordering.Outbox"));
        services.AddSingleton<OutboxMetrics>();

        // §13.6's stuck-process gauge over §9.6's saga, on the same bounded connection.
        services.AddProcessStats(sp =>
            new FulfilmentProcessStats(
                new SqlConnectionFactory(metricsConnectionString),
                sp.GetRequiredService<IOptions<OrderFulfilmentTimeouts>>(),
                sp.GetRequiredService<IPriceHoldRules>()));

        // Constructs the metrics singletons at start, before the bus, so they exist for the first message (§13.6).
        services.AddHostedService<MetricsInitialiser>();

        // §8's two connections, read eagerly, so a missing key stops the host.
        services.AddRedisConnections(configuration);

        // ADR-314's packing step, off unless set, and how long ADR-330's claim lasts; handed over as the value,
        // since §4.2's list keeps Microsoft.Extensions.Options out of Application.
        services
            .AddOptions<OrderFulfilmentOptions>()
            .Bind(configuration.GetSection(OrderFulfilmentOptions.SectionName))
            .Validate(
                o => o.ClaimTimeout > TimeSpan.Zero,
                $"{OrderFulfilmentOptions.SectionName}:{nameof(OrderFulfilmentOptions.ClaimTimeout)} must be above " +
                "zero, or no packer could hold an order.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<OrderFulfilmentOptions>>().Value);

        // How long a customer has to answer ADR-335's proposal, handed over the same way.
        services
            .AddOptions<OrderAmendmentOptions>()
            .Bind(configuration.GetSection(OrderAmendmentOptions.SectionName))
            .Validate(
                o => o.ConsentTimeout > TimeSpan.Zero,
                $"{OrderAmendmentOptions.SectionName}:{nameof(OrderAmendmentOptions.ConsentTimeout)} must be above " +
                "zero, or no customer could accept a proposal.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<OrderAmendmentOptions>>().Value);

        // How long a cart nobody changes is kept (ADR-349, ADR-350).
        services
            .AddOptions<CartOptions>()
            .Bind(configuration.GetSection(CartOptions.SectionName))
            .Validate(
                o => o.AbandonedAfter > TimeSpan.Zero,
                $"{CartOptions.SectionName}:{nameof(CartOptions.AbandonedAfter)} must be above zero, or no cart " +
                "would outlast the pass that reads it.")
            .Validate(
                o => o.VisitorAbandonedAfter > TimeSpan.Zero,
                $"{CartOptions.SectionName}:{nameof(CartOptions.VisitorAbandonedAfter)} must be above zero, or no " +
                "visitor's cart would outlast the pass that reads it.")
            .ValidateOnStart();

        // How long a shared cart's link and a returned copy last (ADR-355), handed over the same way.
        services
            .AddOptions<SharedCartOptions>()
            .Bind(configuration.GetSection(SharedCartOptions.SectionName))
            .Validate(
                o => o.Window > TimeSpan.Zero,
                $"{SharedCartOptions.SectionName}:{nameof(SharedCartOptions.Window)} must be above zero, or every " +
                "link would expire as it is made.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<SharedCartOptions>>().Value);

        // What a regular purchase is and how long one is remembered (ADR-353), handed over the same way.
        services
            .AddOptions<RegularPurchaseOptions>()
            .Bind(configuration.GetSection(RegularPurchaseOptions.SectionName))
            .Validate(
                o => o.Window > TimeSpan.Zero,
                $"{RegularPurchaseOptions.SectionName}:{nameof(RegularPurchaseOptions.Window)} must be above zero, " +
                "or no order would be read.")
            .Validate(
                o => o.MinPurchaseDays >= 2,
                $"{RegularPurchaseOptions.SectionName}:{nameof(RegularPurchaseOptions.MinPurchaseDays)} must be at " +
                "least two, or there would be no interval to estimate from.")
            .Validate(
                o => o.RunningOutAhead >= TimeSpan.Zero,
                $"{RegularPurchaseOptions.SectionName}:{nameof(RegularPurchaseOptions.RunningOutAhead)} must not be " +
                "negative.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RegularPurchaseOptions>>().Value);

        // ADR-337's table of tax rates, none unless set, handed over the same way.
        services
            .AddOptions<OrderingJurisdictionOptions>()
            .Bind(configuration.GetSection(OrderingJurisdictionOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OrderingJurisdictionOptions>, OrderingJurisdictionValidator>();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<OrderingJurisdictionOptions>>().Value.Tax);

        // ADR-345's charges beside the goods, none unless set, handed over the same way.
        services
            .AddOptions<PricingOptions>()
            .Bind(configuration.GetSection(PricingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PricingOptions>, PricingOptionsValidator>();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<PricingOptions>>().Value);

        // How long a price is held, followed as the operator's file changes.
        services.AddSingleton(sp => new ReloadingPriceHoldRules(
            configuration,
            sp.GetRequiredService<IOptions<OrderFulfilmentTimeouts>>(),
            sp.GetRequiredService<ILogger<ReloadingPriceHoldRules>>()));
        services.AddSingleton<IPriceHoldRules>(sp => sp.GetRequiredService<ReloadingPriceHoldRules>());
        services.AddHostedService(sp => sp.GetRequiredService<ReloadingPriceHoldRules>());

        // Registered whoever prices, so MetricsInitialiser can name it; the built-in rule records nothing.
        services.AddSingleton<PricingMetrics>();

        // How late a changed price reaches §6.6's copy (§13.3).
        services.AddSingleton<PriceCopyMetrics>();

        // The bus (§9); AddMassTransit registers its own readiness check.
        services.AddMassTransitMessaging(configuration);

        // What wakes §9.4's loop at a commit, on the context and checked at start (ADR-228).
        services.AddOutboxWake<OrderingDbContext>();

        // §9.4's poll loop. The generic overload records the ImplementationType §12.4's fixture removes it by.
        // After the bus, since hosted services stop in reverse and the dispatcher drains into a live transport.
        services.AddHostedService<OutboxDispatcher>();

        // The carts nobody returned to (ADR-349).
        services.AddHostedService<AbandonedCartService>();

        // The regular purchases past their window (ADR-353).
        services.AddHostedService<ForgottenPurchaseService>();

        // The reminders that something is running out (ADR-364).
        services.AddHostedService<RunningOutReminderService>();

        // §9.4's, §9.5's and §8.5's retention. Last, so first stopped: an interrupted purge loses nothing.
        services.AddHostedService<RetentionPurgeService>();

        // §6.5's read side, singleton as E.2.6's sample has it, on the runtime key rather than the migrator's (§7.1).
        services.AddSingleton<IDbConnectionFactory>(
            new SqlConnectionFactory(configuration.GetConnectionString("Ordering")!));

        // Readiness lives here, not in Common.Web, because it needs the connection strings (§13.5). Both Redis
        // instances, since AbortOnConnectFail is false and §8.1 gives them different servers.
        services
            .AddHealthChecks()
            .AddSqlServer(configuration.GetConnectionString("Ordering")!, name: "sql", tags: ["ready"])
            .AddRedis(
                configuration.GetConnectionString(RedisConnections.Cache)!,
                name: "redis-cache",
                tags: ["ready"])
            .AddRedis(
                configuration.GetConnectionString(RedisConnections.Coordination)!,
                name: "redis-coordination",
                tags: ["ready"]);

        return services;
    }
```

Three reasons live here alone, and so do three absences.
`SqlConnectionFactory` is registered as an instance because it takes the
connection string, so a type registration leaves the container no constructor
to satisfy and `ValidateOnBuild` refuses the host; a singleton is safe because
the connections it hands out are the caller's to dispose.
`MessageTypeMapValidator` is registered before the dispatcher because hosted
services start in order. `Money` has a private constructor, so without its
converter it deserialises to a zero amount and a null currency and nothing
says so (§9.4).

The absences are registrations made elsewhere. `ICurrentUser` and
`AddHttpContextAccessor` belong to `AddCommonWebDefaults` (§11.4, §13.2):
neither names a service, and the implementation reads `IHttpContextAccessor`,
which arrives with a `FrameworkReference` that among the building blocks only
`Common.Web` has. `IIdempotencyStore` arrives with `AddRedisConnections`, which
registers `RedisIdempotencyStore` (§8.5), because a service either has Redis or
does not (§8.2). And there is no `ITokenCache`, `ClientCredentialsHandler` or
`ServiceIdentityOptions`, because Ordering calls no peer synchronously and so
holds no outbound identity of its own (§9.7, §11.5). `AddPricingStep` below
registers the one third party it may call, a pricing service that takes a key,
and the worker that ends what was reserved there.

And `src/Services/Ordering/Ordering.Api/Program.cs`, the body of its `Build`
([§4.2](04-solution-structure.md)):

```csharp
        WebApplicationBuilder builder = HostPlacement.CreateBuilder<Program>(args, placement);

        // Refuse to start on an unsatisfiable dependency or a captured scope, rather than on the first request.
        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });

        // Before the defaults, whose reporter logs a reload of it that failed.
        builder.Configuration.AddPriceHoldFile();

        builder.AddCommonWebDefaults();                 // §13.2
        builder.Services.AddOrderingApplication();       // §6.2
        builder.Services.AddOrderingInfrastructure(builder.Configuration);   // §4.2, §7.1
        builder.Services.AddPricingStep(builder.Configuration, builder.Environment);   // ADR-055, ADR-347
        builder.Services.AddExceptionHandler<CustomerLockNotTakenExceptionHandler>();   // §10.5's 503 for a held lock

        // Appendix C's OpenAPI deliverable: document only, no UI.
        builder.Services.AddCommonOpenApi();

        // ADR-052's and ADR-365's server halves; no interceptor, as the only caller-supplied value is parsed before
        // the dispatcher.
        builder.Services.AddGrpc();

        // RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4). No orders:admin policy and
        // no orders:personal-data one: each is a claim its handler reads.
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(OrderingPermissions.Write, p => p.RequirePermission(OrderingPermissions.Write))
            .AddPolicy(OrderingPermissions.Cancel, p => p.RequirePermission(OrderingPermissions.Cancel))
            .AddPolicy(
                OrderingPermissions.DeliveryAddress,
                p => p.RequirePermission(OrderingPermissions.DeliveryAddress))
            .AddPolicy(OrderingPermissions.SagaRead, p => p.RequirePermission(OrderingPermissions.SagaRead))
            .AddPolicy(OrderingPermissions.List, p => p.RequirePermission(OrderingPermissions.List))
            .AddPolicy(OrderingPermissions.Fulfil, p => p.RequirePermission(OrderingPermissions.Fulfil));

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's nosniff, above everything, so every response carries it, the handler's 500 included.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseCommonRequestTimeouts();   // §9.7 — below the exception handler, which would answer 499

        // §10.5's error shape for the bodiless challenge and forbid the middleware below writes.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4 — evaluates the permission policies

        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token
        app.MapOpenApi();

        app.MapOrderEndpoints();          // §11.4 — the group fails closed
        app.MapRegularPurchaseEndpoints();   // ADR-353
        app.MapCartEndpoints();           // ADR-349
        app.MapVisitorCartEndpoints();    // ADR-350, anonymous: the caller's proof is the cart's token
        app.MapSharedCartEndpoints();     // ADR-355, the link's read anonymous
        app.MapPackingEndpoints();        // ADR-330, behind orders:fulfil

        RouteGroupBuilder grpc = app.MapGrpcPort();   // §9.7

        // ADR-052, on the Http2 endpoint appsettings.json declares; [Authorize] travels on the service class, and
        // Get reads one address.
        grpc.MapGrpcService<DeliveryAddressService>().RetrySafe(RetrySafety.ReadOnly);

        // ADR-365, on the same endpoint: the caller's own profile, for the BFF's assistant.
        grpc.MapGrpcService<RegularPurchaseService>().RetrySafe(RetrySafety.ReadOnly);

        return app;
```

Ordering's permission policies are registered here rather than inside either
helper, because Application knows nothing about HTTP and `Common.Web` must not
know Ordering's names; a policy an endpoint names and nothing registers throws
on the first request that reaches it, never at startup. A constant names each
one, so the compiler compares the name written here with the one at the
endpoint. `Program` is declared `public partial` rather than opened with
`InternalsVisibleTo` because it does not have to name the assemblies that
consume it, `Ordering.TestSupport` and `Ordering.Api.Tests` among them, each of
which `InternalsVisibleTo` would have to list.

### E.2.7 The cases the chapter compares against

- **A gRPC service in its own namespace.** Ordering's `DeliveryAddressService`
  is in `.Grpc` (ADR-052), outside `.Endpoints`, which is why a namespace
  selector would miss it.
- **The callees of the BFF's hops.** The stubs that `Web.Bff.TestSupport`
  holds are Catalog's, with the server half of `pricing.proto`,
  Inventory's, with that of `stock.proto`, and Notifications', with the
  server halves of `devices.proto` and `preferences.proto`, and Ordering's,
  with that of `regular_purchases.proto`; the `PricingContract` is linked into
  `Catalog.Api.Tests`.
- **A bound only one service enforces.** Catalog's id ceiling, which
  `GetPricesValidator` holds, is the case to compare against
  [ADR-045](adr/ADR-045-the-checkout-quote-takes-quantities.md)'s shared
  `OrderLimits`, which the BFF's quote and Ordering's command both enforce.
- **A host that calls no peer synchronously.** Ordering calls none, so it
  holds no `ITokenCache`, `ClientCredentialsHandler` or
  `ServiceIdentityOptions` (§9.7, §11.5).
- **A readiness check the BFF leaves out.** The BFF's readiness set does
  not include Catalog's hop (§13.5).

### E.2.8 The scaffold template

`tools/new-service` has no template directory. It reads
`src/Services/Catalog` at run time, so Catalog is the template: its wiring
is copied and its domain is not. Catalog's `Product`, its command, its
query and its endpoints are excluded by name, and any file under
`src/Services/Catalog` the script cannot classify as template or slice
stops the run. The script renames every casing of `Catalog` after it
applies its patches, which is why a gate that named `Catalog` in a list
would reach the new service with the name replaced.

## E.3 §5, §7 and §8: aggregates, persistence and caching

This section holds what [§5](05-tactical-ddd.md), [§7](07-persistence.md)
and [§8](08-caching-redis.md) no longer name: which reference service each
sample comes from, and the cases the rules there were drawn from. Each
sub-section is cited by the chapter that lost the fact. The roster of
services itself is [E.1](#e1-2-and-3-the-service-roster-and-the-context-map).

### E.3.1 §5: the Order samples

Every `Service` in §5's samples stands for `Ordering`, the service that owns
the `Order` aggregate. The chapter writes the placeholder and the reference
domain spells the name:

| Where in §5 | The chapter writes | The reference domain has |
|---|---|---|
| §5.2, `OrderId` | `namespace Service.Domain.Orders;` | `namespace Ordering.Domain.Orders;` |
| §5.3, `Money` | `namespace Service.Domain.Common;` | `namespace Ordering.Domain.Common;` |
| §5.4, `Order` | `namespace Service.Domain.Orders;` | `namespace Ordering.Domain.Orders;` |
| §5.4, the comment above the `OrderPlacedDomainEvent` raise | "so the stock owner can reserve stock (§9.6)" | "so Inventory can reserve stock (§9.6)": Inventory is the stock owner |
| §5.5, the events | `namespace Service.Domain.Orders.Events;` | `namespace Ordering.Domain.Orders.Events;` |
| §5.5, the comparison table's Example row | `Common.Contracts.Service.V2.OrderConfirmed` | `Common.Contracts.Ordering.V2.OrderConfirmed` |
| §5.5, the paragraph on shared type names | `Common.Contracts.Service.V2.OrderPlaced` | `Common.Contracts.Ordering.V2.OrderPlaced` |
| §5.6, `IOrderRepository` | `namespace Service.Domain.Orders;` | `namespace Ordering.Domain.Orders;` |

### E.3.2 §7: persistence

The reference domain's names behind the samples and the cases of §7:

| Where in §7 | The chapter writes | The reference domain has |
|---|---|---|
| §7.1, the Compose and CI provisioning sample | `USE [<Service>];`, `[<service>-runtime]`, `[<service>-migrator]`, `$(<Service>RuntimePassword)`, `$(<Service>MigratorPassword)` and `SCHEMA::[<service>]` | `USE [Ordering];`, `ordering-runtime`, `ordering-migrator`, `OrderingRuntimePassword`, `OrderingMigratorPassword` and the schema `ordering`; the connection strings `ConnectionStrings__Ordering` and `ConnectionStrings__OrderingMigrator` stay in the sample as that service's spelling |
| §7.2, the `AddTransactionalOutboxEntities` paragraph | "an `IEntityTypeConfiguration<InboxState>` written in the service's Infrastructure project" | "written in `Ordering.Infrastructure`" |
| §7.2, the mapping excerpt | "`OrderConfiguration`, which holds the whole mapping" | `OrderConfiguration.cs` in `Ordering.Infrastructure/Persistence` holds the whole mapping |
| §7.4, the library's technical tables row | "A service has any of them only if it holds a saga" | Ordering is the only service with any of them, because it holds the only saga ([§9.6](09-messaging.md)) |

The case behind §7.3's pessimistic update stays in the chapter as evidence
and cites this section for its facts. Inventory's stock is the exception to
optimistic concurrency: stock reservation is genuinely contended, because the
same SKU may be reserved by many concurrent orders, and optimistic retry
loops degrade badly under that load. The statement is the `TakeSql` of
`SqlStockLedger` in `Inventory.Infrastructure/Persistence`, against the
`inventory.LocationStocks` table, and the instant the ledger then writes to the
product's `inventory.StockItems` row is the `OccurredAt` of the
`StockLevelChanged` that write publishes ([§3.2](03-bounded-contexts.md),
[ADR-318](adr/ADR-318-stock-is-kept-per-location-and-batch-and-a-line-naming-no-location-goes-whole-to-the-first-enabled-one-2497.md)).
A bare clock reading in both places fails: the second writer can take an
earlier instant than the first, and Catalog's projection then keeps the older
level.

### E.3.3 §8: caching

The reference domain's names behind §8's rules and samples:

| Where in §8 | The chapter writes | The reference domain has |
|---|---|---|
| §8.1, the `ApplicationName` example | "a host deployed as `Service.Api` takes `~Service.Api:*`" | "a host deployed as `Ordering.Api` takes `~Ordering.Api:*`" |
| §8.2, the one-product read | "A real one-product read may not be this handler" | **Catalog's real one-product read is not this handler, and it caches through `IProductReadCache`.** `GetProductHandler` ([§6.5](06-cqrs.md)) returns `ProductPageDto`, still Dapper at level 1, read through `HybridCache` keyed by `ProductCacheKeys.Key` and tagged `product:{id}`. Its text, attributes, category and gallery each have one: `ProductTextCacheInvalidator` drops the key on the `Local` row staged for `ProductTextChangedDomainEvent` ([ADR-304](adr/ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)), `ProductAttributesCacheInvalidator` drops the key on the `Local` row staged for `ProductAttributesChangedDomainEvent`, `ProductCategoryCacheInvalidator` on the one staged for `ProductCategorisedDomainEvent` ([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)), and `ProductGalleryCacheInvalidator` on the one staged for `ProductGalleryChangedDomainEvent` ([ADR-300](adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)), while `PricePerKilogramOrLitre` is computed after the read from the price it returns, so no entry holds one ([ADR-295](adr/ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)). The row carries Inventory's stock level, which `StockLevelProjection` writes, so that projection drops the key after its upsert; the price and the withdrawal are dropped by `ProductPriceCacheInvalidator` and `ProductWithdrawalCacheInvalidator`, `Local` rows staged for `PriceChangedDomainEvent` and `ProductDiscontinuedDomainEvent` (§8.4). A miss is never stored (the load throws on it, which `HybridCache` does not cache, and the adapter turns that back into no row), so an id anyone can send leaves nothing behind. Another replica's level 1 copy lives until `CacheDefaults.LocalCacheExpiration`, which is the staleness this read accepts. The listing stays uncached |
| §8.4, the sequence diagram | participants "Owning API" and "Consuming service" | participants "Catalog API" and "Ordering" |
| §8.4, the local lane | "The owner's own invalidation goes through the local outbox lane" | "Catalog's own invalidation goes through the local outbox lane, not an inline call after commit" (ADR-018) |
| §8.4, the first-cache rule | "A service that caches nothing stages the `Broker` row alone" | Catalog's price change stages the `Broker` row and, since the one-product read is cached, a `Local` row for `PriceChangedDomainEvent`, as does a withdrawal; a rename stages the `Broker` row for `ProductRenamedDomainEvent` and the `Local` row for `ProductTextChangedDomainEvent`, and an attribute change, which no contract carries, stages the `Local` row alone, as does a change of a description alone; the `Local` half arrived with that read, beside its handler. A service that still caches nothing stages the `Broker` row alone |
| §8.4, the consumer | "a consumer that caches nothing through `HybridCache`", whose one `PriceChanged` handler is a projection | The consumer's side is Ordering's: Ordering caches nothing through `HybridCache`, so its one `PriceChanged` handler is `ProductPriceProjection` ([§6.6](06-cqrs.md)), which updates the price table the write path reads. The first cached projection of Catalog data brings the second handler with it, in `Ordering.Infrastructure` beside the projection |
| §8.4, the invalidator sample | `namespace Service.Infrastructure.Caching;` | `namespace Ordering.Infrastructure.Caching;` |
| §8.5, the Redis claim | "a service's own `Infrastructure.Idempotency` namespace" | `Ordering.Infrastructure.Idempotency`, beside the service that uses it: the obvious home §8.5 rejects, since the code is `Common.Infrastructure.Idempotency` |
| §8.5, the opt-in test | "`IdempotencyOptInTests.cs` in every service's `Application.Tests` project" | Ordering's is `tests/Ordering.Application.Tests/IdempotencyOptInTests.cs` |
| §8.5, the replay test | "A service's `Api.Tests` posts the same `CommandId` twice" | `Catalog.Api.Tests` posts the same `CommandId` twice through a real Redis and asserts one product and one identical response |
| §8.5, the test doubles | "A service's callers, stated through its own `TestAuthHandler`" | Ordering's callers, stated through its `TestAuthHandler` |

## E.4 §6: CQRS and its projections

### E.4.1 The level each service reads at

[§6.1](06-cqrs.md)'s two levels are used as follows. Catalog, Inventory,
Payments and Shipping read at level 1. Ordering is the service that escalates
to level 2, and [E.4.5](#e45-the-ordering-escalation) is its case. The one
level 2 read outside Ordering is the stock level a Catalog product read joins:
a local projection, `StockLevelProjection` in
`Catalog.Infrastructure/Projections/`, of Inventory's stock events
([§3.2](03-bounded-contexts.md)), each level padded to a page of its own
([ADR-183](adr/ADR-183-a-stock-level-is-padded-to-a-page-of-its-own-1647.md)).
Payments' order record and Shipping's
`DeliveryAddresses` are not read models that serve a query, so they are not
level 2.

### E.4.2 The registration scan and its test

Every service's two registration methods call `AddPluggableFrom` on their own
assembly: `<Service>.Application/DependencyInjection.cs` and its
`Infrastructure` sibling. Ordering's are
`Ordering.Application/DependencyInjection.cs` and
`Ordering.Infrastructure/DependencyInjection.cs`.

The registration test of [§6.2](06-cqrs.md) is Ordering's,
`tests/Ordering.Api.Tests/RegistrationTests.cs`. It resolves from the host the
integration fixture starts, which runs `AddOrderingApplication` and
`AddOrderingInfrastructure`, derives its assemblies from the host's references
that begin `Ordering.`, and carries a companion,
`The_scan_reaches_both_layers_that_hold_handlers`, asserting that the derived
set holds `Ordering.Application` and `Ordering.Infrastructure`.

The three guards' worked examples: `IProductPriceReader` unregistered fails
`ValidateOnBuild`, because `OrderPricer` needs it;
`ProductPriceProjection` unregistered fails only the registration test; and
`ServiceIdentityOptions` unbound fails only `ValidateOnStart`. The queue
`ordering-catalog-events` binds Catalog's product events
([§9.8](09-messaging.md)), so an unregistered `ProductPriceProjection` is also
a message on the error queue for each event it alone handles, and a
`ProductPublished` acknowledged by the other two with no price.

The EF implementation of `IUnitOfWork` is the shared `EfUnitOfWork`
([§6.3](06-cqrs.md)), which every service registers. The test that a handler
which writes raw and then fails leaves no row,
`The_behaviour_leaves_no_row_when_a_handler_writes_raw_and_then_fails`, is in
each service's `DatabaseSmokeTests.cs`, Ordering's in
`tests/Ordering.Api.Tests/`. The transaction behaviour's reason for forbidding
a network call is the dependency Ordering would otherwise take on Catalog: a
slow Catalog would make Ordering look down.

### E.4.3 PlaceOrder and where its prices come from

`PlaceOrderCommand`, its validator and its handler are in
`Ordering.Application/Orders/PlaceOrder/`. Its operation name is
`ordering.order.place`, and the bounds its validator shares with `Web.Bff` are
`OrderLimits`. A product with no available price fails with
`order.products_unavailable`, an `Error.Rule` answered as a 422, and a
quantity that is not a multiple of its product's step with
`order.quantity_off_step`, another, and one too small to cost a minor unit
with `order.quantity_below_minor_unit`
([ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)).
The description of each of the three names the ids of the products it refuses,
so whoever reads the refusal can tell which lines it is about, and the problem
carries the same ids as an array, `products`, for a client to mark them by
([§10.5](10-api-gateway.md),
[ADR-375](adr/ADR-375-an-error-may-name-the-ids-a-refusal-is-about-which-the-problem-carries-as-a-member-the-service-names-2898.md)).
Its `substitution` is `allow`, `ask` or `refuse`, what a packer may do with a
product the customer did not order; it is `ask` where it is left out, and any
other code is a 400
([ADR-334](adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)).
Under `ask` the product is put to the customer before it goes on
([ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)).
Each item may name the location it is filled from, which is where a sourcing
step's choice enters; a product named at two is a 400
([ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)).

`QuoteOrderQuery`, in `Ordering.Application/Orders/QuoteOrder/`, answers
`POST /v1/orders/quote` with the breakdown of the order that content would
place. `OrderPricer`, in `Ordering.Application/Orders/Pricing/`, computes both,
and what a cart comes to,
and `BuiltInPricing` beside it is the pricing step: a flat delivery charge for
each currency, and every code refused as `order.code_unknown`. Where
`Ordering:Pricing:Mode` is `External`, `HttpPricingStep`, in
`Ordering.Infrastructure/Pricing/`, takes its place: it asks a pricing service
over [the neutral protocol](../protocols/README.md) for the charges and the
discounts, refuses a code as `order.code_refused` with the service's reason, or
as `order.code_unknown` where that reason is `unknown`, and answers
`order.pricing_unavailable` where the service does not
([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)).
The problem of either refusal of a code carries the code as `refusedCode`, and
`order.code_refused` the service's reason as `reason`
([§10.5](10-api-gateway.md),
[ADR-385](adr/ADR-385-an-error-may-carry-named-text-which-the-problem-carries-as-members-2994-amending-adr-375.md)).
An order is reserved there and not only quoted, on a row in
`ordering.PricingReservations` that `ReservationWorker`, beside the step,
settles by the order's status
([ADR-352](adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).
An order that costs more than its `quotedTotal`, or may come to more than its
`quotedUpperBound`, is refused as `order.total_changed`
([ADR-345](adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)).
One that names a `cartVersion` the cart is no longer at, or items the cart does
not hold, is refused as `order.cart_changed`, and one placed from its cart
empties it ([E.6.17](#e617-the-cart),
[ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)).
One may name the payment channel it is paid through, as `paymentChannel`. Ordering refuses only a name of the wrong
shape and hands the rest on with `OrderPlaced`; [E.5.3](#e53-the-fulfilment-saga) says what Payments makes of it.
Where `Ordering:PriceHold` is on, which it is not as shipped, the order placed stores until when its prices are held, by
`IPriceHoldRules`, the rules an operator changes while the host runs. A quote is held to no time
([ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)).

Prices are Catalog's. `IProductPriceReader` is implemented by
`ProjectedPriceReader`, in `Ordering.Infrastructure/Persistence/`, over
`ordering.ProductPrices`, which Catalog's `ProductPublished`, `PriceChanged`
and `ProductDiscontinued` keep current, less each product whose row in
`ordering.ProductSuspensions` says suspended, a mark only `ProductSuspended`
and `ProductResumed` move ([ADR-291](adr/ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)),
each with the unit, the step and the tax category `ordering.ProductUnits`
holds for it. A seller names that category when publishing, or once afterwards
with `SetTaxCategoryCommand`
([ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)).
The gRPC pricing client of
[§9.7](09-messaging.md) is a different caller, the BFF's.
`PublishProductValidator` and its rule for a name are
[ADR-085](adr/ADR-085-a-published-products-name-is-visible-text-and-its-thumbnail-is-https-from-a-host-the-seller-chooses.md)'s, and its rule for an image is
a key's bound, which [E.6.11](#e611-the-product-image-upload) and
[ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)
own.

### E.4.4 The queries of Ordering and Catalog

Ordering's queries in `src/` are `QuoteOrderQuery`
([E.4.3](#e43-placeorder-and-where-its-prices-come-from)), `GetCartQuery`
([E.6.17](#e617-the-cart)), `GetVisitorCartQuery`
([E.6.18](#e618-the-visitors-cart)), `GetSharedCartQuery` and
`GetReturnedCartsQuery` ([E.6.21](#e621-the-shared-cart)),
`GetRegularPurchasesQuery`
([E.6.20](#e620-what-a-customer-buys-regularly)), `GetDeliveryAddressQuery`,
`GetSagaStateQuery`,
`GetOrdersQuery`, the staff order list
([E.6.15](#e615-the-staff-order-list)), and `GetPackingQueueQuery` and
`GetPackingOrderQuery`, which read `ordering.Orders` itself because a claim
must be seen as soon as it is taken, and `FindPackingProductsQuery`, the
packer's product search over the tables Catalog's events feed
([E.6.16](#e616-the-packing-workspace)). The order-history
query of [§6.5](06-cqrs.md), `GetOrderSummariesQuery` with
`Ordering.Application.Orders.GetOrderSummaries`, is specified and not built:
the buyer's order history is the BFF's
([ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)).
Its level 1 form sums a total from `ordering.OrderLines` and
`ordering.OrderCharges`, tax included, because `ordering.Orders` has no
`TotalAmount` column
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md),
[ADR-339](adr/ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)).

Catalog's `GetPrices` is the one enumerating query exempt from pagination; its
ceiling is `GetPricesValidator.MaxProductIds`. `SearchPricesQuery` answers the
same rows for the products a few words find, cut at
`SearchPricesHandler.MaxLimit`
([ADR-351](adr/ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)).
Catalog's one-product read,
`GET /v1/catalog/products/{id}`, is `GetProductQuery` and answers with
`ProductPageDto`, whose `QuantityAvailable` is `null` for a level Inventory
has never reported and whose `Localisations` carry the product's text per
locale ([ADR-284](adr/ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)),
whose `PricePerKilogramOrLitre` is `null` for a product neither sold by
nor holding a stated mass or volume ([ADR-295](adr/ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)),
and whose `Gallery` is the URLs of its images in the order its seller set
([ADR-300](adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)).
Its listing, `GetProductsQuery`, adds `Q`, `Sort` (one of `ProductSort`'s
values) and `Category`, and `ProductCursor` carries all three through
`Cursor.Wrap`
([ADR-073](adr/ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md),
[ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
[ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)),
and its row carries `PricePerKilogramOrLitre` and the `Unit` as the page's
does ([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)),
and the `QuantityStep` a quantity is ordered in
([ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)). Its page is
`ProductListPage`, which names the query a searched page answered where it
corrected `Q`, and `GetProductSuggestionsQuery` suggests names for a prefix,
cut at `GetProductSuggestionsHandler.MaxLimit`
([ADR-312](adr/ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md)). The category
tree is `GetCategoriesQuery`, every `CategoryDto` in one response, which
`Category.MaxCategories` bounds. `GetProductsQuery` and `GetCategoriesQuery`
take a `Locale`: a name is the one stored under that tag, else under its
language subtag, else the product's or the category's own, and the operator
sets a category's with `LocaliseCategoryCommand`
([ADR-377](adr/ADR-377-the-product-listing-and-the-category-tree-are-named-in-the-locale-asked-for-2905.md)).

### E.4.5 The Ordering escalation

The trigger is the customer order history screen, which needs product names and
images that live in Catalog. The escalation is Ordering's and its lifecycle
half is built: `OrderSummaryProjection` keeps `ordering.OrderSummaries` from
the lifecycle events, `OrderPlacedDomainEvent`,
`OrderStockConfirmedDomainEvent`, `OrderRepricedDomainEvent`,
`OrderConfirmedDomainEvent`, `OrderPackedDomainEvent`,
`OrderAmendedDomainEvent`, `OrderShippedDomainEvent` and
`OrderCancelledDomainEvent`, records [§13.3](13-observability.md)'s counters
of them, and gives Ordering's `projection.lag` its first writer. The counters of
a held price are `PriceHoldMetricsProjection`'s, from `OrderConfirmedDomainEvent`,
`OrderPriceHoldExtendedDomainEvent`, `OrderRepricedDomainEvent`,
`OrderPriceProposalClosedDomainEvent` and `OrderCancelledDomainEvent`. Not built: the
thumbnail in `ordering.Products`, the `ProductPublished` handler that writes it,
and the history query at either level.

| Table | Fed by | Read by |
|---|---|---|
| `ordering.OrderSummaries` | The lifecycle events above, on the local lane | `GetOrdersHandler`, the staff order list; and the escalated history query, which replaces the level 1 one |
| `ordering.Products` | Catalog's `ProductPublished` and `ProductRenamed`, from the broker | `IProductPriceReader`, for the name an order line keeps; `GetPackingOrderHandler`, which shows a product it has no row for with no name, and `FindPackingProductsHandler`, which does not find one; `IRegularPurchaseReader` and `ISharedCartReader`, which show such a product with no name; and the same query, to resolve the ids a summary stores |
| `ordering.ProductBarcodes`, `ordering.ProductBarcodeStamps` | Catalog's `ProductPublished` and `ProductIdentifiersChanged` | `FindPackingProductsHandler` reads the first, and only the upsert that replaces it the second |
| `ordering.ProductPrices` | Catalog's `PriceChanged`, `ProductPublished` and `ProductDiscontinued` | `IProductPriceReader`, for an order and for its quote, and `FindPackingProductsHandler` |
| `ordering.ProductWithdrawals` | Catalog's `ProductDiscontinued` | The price upsert, which consults it and nothing else reads |
| `ordering.ProductSuspensions` | Catalog's `ProductSuspended` and `ProductResumed` | `IProductPriceReader` and `FindPackingProductsHandler`, which leave out a product it marks |
| `ordering.ProductUnits` | Catalog's `ProductPublished` | `IProductPriceReader`, which reads a product it has no row for as a piece with no tax category, `GetPackingOrderHandler`, which shows such a product with no step, `FindPackingProductsHandler`, which reads it as the reader does, as `IRegularPurchaseReader` and `ISharedCartReader` do, and `OrderSummaryProjection`, which counts the lines taxed at the default by it ([ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)) |

`RegularPurchaseProjection` is Ordering's second projection of its own events,
and the one that stores nothing from them: it has a customer's profile derived
again from `ordering.Orders` ([ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)).

`OrderSummaryProjection` implements `IProjectionHandler<T>`, for Ordering's own
events, and `ProductPriceProjection`, `ProductNameProjection` and
`ProductBarcodeProjection` implement `IIntegrationEventHandler<T>`, for
Catalog's. Each is a file of its name in
`Ordering.Infrastructure/Projections`.
`OrderStockConfirmedDomainEvent` is absent from [§9.3](09-messaging.md)'s
publish allow-list as internal bookkeeping no service subscribes to
([§3.2](03-bounded-contexts.md)); `OrderStatus.AwaitingPayment` is a
state only Ordering's own reads show, and a buyer is shown it as `placed`
([E.6.10](#e610-the-buyers-order-read)).

### E.4.6 The price projection's rebuild

Catalog republishes the facts it still holds from its migrator image, with
their original stamps
([ADR-090](adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
which is the rebuild procedure for `ordering.ProductPrices`,
`ordering.Products` and `ordering.ProductBarcodes`, because Ordering has no
source of truth for any of them. The barcodes' stamps are rows of
`ordering.ProductBarcodeStamps`, so a rebuild that empties the first table
empties the second with it, or the republish is refused as already applied. Each
stamp is a column of the product's row in Catalog, which orders a
product's events by its row version
([ADR-075](adr/ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)).
Everything published before `ordering-catalog-events` was first declared is
absent from Ordering, because the broker drops what no queue is bound for, and
a product published before `ordering.Products` was first written has no name
there until a republish or a rename
([ADR-333](adr/ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md)),
nor one identified before `ordering.ProductBarcodes` was its barcodes until a
republish or a change of them
([ADR-360](adr/ADR-360-the-packers-product-search-matches-a-barcode-whole-from-the-set-ordering-keeps-of-each-product-2523.md)).

## E.5 §9: messaging and the sagas

[§9](09-messaging.md) states the rules; this section holds the reference
domain's cases that its evidence blocks and its one saga argue from. A queue
name, a contract's members and a retry ladder's numbers are the code's
([ADR-096](adr/ADR-096-a-chapter-names-a-reference-service-only-as-evidence.md)
part 3), so each subsection names the file that holds them and does not copy
them.

### E.5.1 The contracts

Contracts live under `src/BuildingBlocks/Common.Contracts/<Service>/V<n>`, one
namespace per owning service and version, and every event is an
`IIntegrationEvent`.

| Owner | Events it publishes | Commands it accepts |
|---|---|---|
| Ordering | `OrderPlaced`, `OrderConfirmed`, `OrderPacked`, `OrderAmended`, `OrderAmendmentProposed`, `OrderAmendmentAccepted`, `OrderAmendmentClosed`, `OrderRepriced`, `OrderPriceHoldExtended`, `OrderPricesMoved`, `OrderPriceProposed`, `OrderPriceProposalClosed`, `OrderCancelled`, `RegularPurchasesRunningOut` | `CancelOrder`, `ConfirmOrder`, `MarkOrderShipped`, `MarkOrderPacked`, `AmendOrder`, `CancelUnfilledOrder`, `FlagOrderForReview`, `CheckHeldPrices`, `RepriceOrder`, `ExpirePriceWait` |
| Inventory | `StockReserved`, `StockReservationFailed`, `StockReleased`, `StockMoveFailed`, `StockLevelChanged` | `ReserveStock`, `ReleaseStock` |
| Payments | `PaymentAuthorised`, `PaymentDeclined`, `PaymentActionRequired`, `PaymentCaptured`, `PaymentCaptureFailed`, `PaymentRefunded`, `PaymentRefundFailed`, `PaymentReportedAfterCancellation`, `PaymentAttemptEnded`, `SupplementaryPaymentAuthorised`, `SupplementaryPaymentDeclined` | `AuthorisePayment`, `EndPaymentAttempt`, `AuthoriseSupplementaryPayment`, `CapturePayment`, `RefundPayment` |
| Shipping | `ShipmentDispatched`, `ShipmentDelivered` | |
| Catalog | `ProductPublished`, `PriceChanged`, `ProductDiscontinued`, `ProductIdentifiersChanged`, `ProductSuspended`, `ProductResumed`, `ProductRenamed` | |
| Privacy | `PersonalDataDeleteRequested`, `WorkerPersonalDataDeleteRequested`, `PersonalDataDeleteClosed` | `PersonalDataDeleteCompleted` |
| Receipts | `ReceiptIssued`, `ReceiptFailed` | |

[E.1.1](#e11-32-the-service-responsibilities-table)'s Accepts and Consumes columns are the owner of
who binds what. `OrderPlaced`, `OrderConfirmed`, `OrderPacked` and
`OrderCancelled` each carry `ErasedUnder`
([ADR-099](adr/ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md)),
optional on `OrderCancelled`, which is in version 1, and required on the other
three, which are in version 2 alone
([ADR-282](adr/ADR-282-version-2-of-four-contracts-carries-decimal-quantities-and-a-message-is-published-in-one-version-2485.md);
`OrderPacked`'s by [ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)).
`PlacedLine`, `ConfirmedLine`, `PackedLine`, `AmendedLine` and `ProposedLine`
are each their own record, each with its line's name and tax
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md))
and its discount, as `PlacedCharge`, `ConfirmedCharge`, `PackedCharge`,
`AmendedCharge` and `ProposedCharge` are for the order's charges
([ADR-339](adr/ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)),
and `StockLine` and `LineQuantity` are the stock
command's and `AmendOrder`'s, so that versioning an order event does not version
a command. `AmendOrder` may carry an `AddedLine` for each product the customer
did not order, and an `AmendedLine` names the line it was packed in place of;
both members are optional, added to live contracts
([ADR-334](adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)).
`PlacedLine`, `AmendedLine`, `PackedLine` and `AddedLine` may each name the
location the line is filled from, on the same terms
([ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)),
and so may a `LineQuantity`, whose line then moves there. `StockMoveFailed`
answers with an `UnmovedLine` for each one that is held elsewhere than its
order says
([ADR-381](adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)).
A `StockLine` may name the location that holds it, and `StockReserved` answers
with a `ReservedLine` for each line held, naming the location holding it; both
members are optional, added to live contracts
([ADR-328](adr/ADR-328-a-reservation-line-names-its-location-and-a-sweep-on-one-replica-republishes-a-level-as-a-batch-passes-2497.md)).
`StockLevelChanged` names the location whose figure moved and that location's
part of the level, both optional for the same reason, so a consumer that reads
only `QuantityAvailable` is unchanged
([ADR-332](adr/ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)).
`OrderAmended` carries no `ErasedUnder`, since it names no customer
([ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)),
and neither do the three events of a proposal
([ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)),
nor does `OrderRepriced`, whose `RepricedLine` is a record of its own and names its line by id
([ADR-413](adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)),
nor do the three events of a held price, one of which has a `ProposedPrice` for each line whose price changed
([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
`RegularPurchasesRunningOut` is about no order: it names a reminder, the
customer and their `ErasedUnder`, and no product
([ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)).
`AuthorisePayment`, `AuthoriseSupplementaryPayment`, `CapturePayment` and
`RefundPayment` each carry an amount and a currency and no subject
([ADR-028](adr/ADR-028-a-money-movement-command-carries-no-subject.md)), and
`EndPaymentAttempt` the attempt alone; Payments holds the order, payer included,
and derives the subject from it.

The allow-list that turns Ordering's domain events into contracts is
`OrderingIntegrationEventMapper` in `Ordering.Application/Integration`; its
command mappers, one per accepted command, are
`Ordering.Infrastructure/Messaging/CommandMappers.cs`.
`OrderStockConfirmedDomainEvent` is kept off the allow-list on purpose, and the
mapper argues why.

A persisted `MessageType` is written from the domain event's name, for example
`Ordering.Domain.Orders.Events.OrderPlacedDomainEvent`. The rename sample in
§9.4 is that event's, from `OrderPlaced` to `OrderPlacedDomainEvent`, with
`Ordering.Domain.Orders.Events.OrderPlaced` as the old name the alias resolves.
Several handlers of one event under one inbox row are, in §9.5, Ordering's
price, name and barcode projections, all on `ProductPublished`
([§6.6](06-cqrs.md)).

### E.5.2 The queues and broker identities

Each queue name is held once, as a constant, in the owning service's
`DependencyInjection.cs` under `*.Infrastructure/Messaging`, Catalog's being
`StockLevelConsumer.Queue` in that folder and the BFF's under `Web.Bff/Messaging`, in
`DependencyInjection.Ordering.cs` for the order projection's and in
`DependencyInjection.Privacy.cs` for the erasure's; the saga's addresses for them are
`Endpoints` in `Ordering.Infrastructure/Messaging`.

| Service | Command queue | Event queues it declares |
|---|---|---|
| Ordering | `ordering-commands`, `ordering-picking-commands` | `ordering-catalog-events`, `ordering-product-names`, `ordering-product-identifiers`, `ordering-stock-events`, `ordering-fulfilment-saga`, `ordering-proposal-timers`, `ordering-supplement-events`, `ordering-stock-moves`, `ordering-payment-captures`, `ordering-privacy` |
| Inventory | `inventory-commands` | `inventory-events` |
| Payments | `payments-commands` | `payments-events`, `payments-amendment-events`, `payments-privacy` |
| Shipping | | `shipping-events`, `shipping-packing-events`, `shipping-privacy` |
| Notifications | | `notifications-events`, `notifications-amendment-events`, `notifications-reminder-events`, `notifications-receipt-events`, `notifications-privacy` |
| Catalog | | `catalog-inventory-events` |
| Privacy | `privacy-completions` | |
| Receipts | | `receipts-events`, `receipts-privacy` |
| Exchange | | `exchange-events` |
| Web.Bff | | `bff-order-events`, `bff-privacy`, `bff-product-names`, `bff-packing-events`, `bff-amendment-events`, `bff-receipt-events` |

The three queues the saga addresses are `inventory-commands`,
`payments-commands` and `ordering-commands`: `ReserveStock` and `ReleaseStock`
go to the first, `AuthorisePayment` and `EndPaymentAttempt` to the second, and
the seven Ordering commands the saga sends to its own service to the third.
`MarkOrderPacked`,
`AmendOrder` and `CancelUnfilledOrder` come from a picking service and never
from the saga, on `ordering-picking-commands`, which takes nothing else because
an account outside the platform may be granted it
([ADR-338](adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md),
[ADR-394](adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md));
the last may name the revision of the order its sender decided on, and a
confirmed order at another is not ended
([ADR-433](adr/ADR-433-a-picking-service-says-which-revision-it-found-nothing-of-3239.md));
staff who pack send none of them, and ask for the first two over HTTP instead
([E.6.16](#e616-the-packing-workspace))
([ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md),
[ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)).
The projection endpoint carries five of Catalog's events, `ProductPublished`,
`PriceChanged`, `ProductDiscontinued`, `ProductSuspended` and
`ProductResumed`, into Ordering's price projection, and the first of them into
its name and barcode projections as well, to which `ordering-product-names`
carries `ProductRenamed` and `ordering-product-identifiers`
`ProductIdentifiersChanged`; the stock-events endpoint carries `StockReserved`
to the consumer that records it on the aggregate, and the saga's queue carries
it to the machine. `ordering-proposal-timers` carries no event but
`ProposalExpired`, a message of Ordering's own that it schedules to itself when
an amendment is put to the customer
([ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)),
and again when one they accepted waits for its payment.
`ordering-supplement-events` carries Payments' two verdicts on that payment
([ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)),
`ordering-stock-moves` Inventory's `StockMoveFailed`, which puts a line back
where it is held
([ADR-381](adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)),
and `ordering-payment-captures` Payments' `PaymentCaptured`, after which the
amount held comes down to what was kept, never below the total, and follows the
total down
([ADR-398](adr/ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md),
[ADR-410](adr/ADR-410-ordering-bounds-the-amount-held-by-what-a-capture-kept-3112-amending-adr-398.md)).
Shipping reads `OrderPacked` on `shipping-packing-events` alone, a queue no
release before ADR-314's reads.

Each service authenticates to the broker as `<service>-svc`, with `bff-svc`
and `dead-letter-operator` beside them, in
`deploy/compose/rabbitmq/definitions.json`
([ADR-036](adr/ADR-036-the-broker-has-a-per-service-identity.md),
[ADR-072](adr/ADR-072-a-person-replays-dead-letters-as-a-broker-account-of-its-own.md)).
`catalog-svc` therefore has no `write` matching `ordering-commands` or the
Ordering contracts' exchanges, and
`deploy/compose/rabbitmq/check_permissions.py` asserts that no service's `write`
covers another's command endpoint unless its own source sends there.

### E.5.3 The fulfilment saga

`OrderFulfilmentDecisions` is in `Ordering.Application/Fulfilment`, with the
effects it answers with in `FulfilmentDecision.cs`.
`OrderFulfilmentSaga` and `OrderFulfilmentState` are in
`Ordering.Infrastructure/Messaging`, with the scheduled expiry messages in
`FulfilmentTimeouts.cs`. The machine starts on `OrderPlaced` and sends
`ReserveStock`, then `AuthorisePayment`, then `ConfirmOrder` to Ordering's own
queue, and ends on `ShipmentDispatched` with `MarkOrderShipped`.
`AuthorisePayment` asks for the order's authorisation amount, and
`ConfirmOrder` carries the amount Payments authorised
([ADR-315](adr/ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)). Its waits are
on Inventory (`StockTimeout`), Payments for a verdict (`PaymentTimeout`) and for
the end of an attempt (`PaymentEndTimeout`), the order's new price
(`PriceTimeout`), Ordering itself (`ConfirmationTimeout`), Shipping's despatch (`DespatchTimeout`) and a
`ReleaseStock` it sent (`ReleaseTimeout`). Where the order's price is held, the
wait on Payments runs to the end of the hold, and the saga then sends
`CheckHeldPrices` to Ordering's own queue
([ADR-425](adr/ADR-425-the-saga-waits-for-a-payment-until-the-orders-price-is-no-longer-held-3195.md)).

Two services owe `Compensating` an answer, Inventory for the reservation and
Payments for the verdict, which is why it joins on both
([ADR-025](adr/ADR-025-a-saga-state-that-waits-on-two-services-finalises-on-neither-alone.md)).
Inventory consumes `OrderCancelled` directly and answers every release,
including a no-op one
([ADR-024](adr/ADR-024-a-release-answers-for-the-order-not-for-the-reservation.md),
[ADR-029](adr/ADR-029-inventory-releases-on-the-cancellation-not-on-the-sagas-word.md)).
Payments consumes `OrderCancelled` too and voids an authorisation already
taken, or ends a payment still pending on its customer and answers with the
decline `Compensating` waits on
([ADR-235](adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md));
no command undoes an authorisation, so the saga escalates through
`FlagOrderForReview` instead. A payment a provider reports after that
cancellation, and that was not already given back when Start's answer was
applied, is not the saga's to see: Payments publishes
`PaymentReportedAfterCancellation`, which Ordering consumes on
`ordering-commands` and raises as a review of its own
([ADR-241](adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
and for a `Cancelled` intent Payments' worker voids or refunds at the
provider; a capture after the cancellation's void is only reported
([ADR-255](adr/ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)). `PaymentAuthorised` is produced by Payments, so
a missing instance for it always faults. The saga's endpoint takes
MassTransit's own outbox on `OrderingDbContext`
([ADR-032](adr/ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)),
and `FlagOrderForReviewHandler` writes `ordering.OrderReviews` through
`OrderReviews` in `Ordering.Application/Orders`. `MarkOrderShippedHandler`
writes it the same way for a cancelled order whose parcel left
([ADR-437](adr/ADR-437-a-despatch-of-a-cancelled-order-is-a-review-3041-amending-adr-401.md)).

Payments opens an order's payments on the channel `OrderPlaced` names, its supplements and later attempts included, and
on the default where it names none. A payment under a name no channel has, or one that is not offered, is
declined as `channel_unknown` with no provider called: `PaymentDeclined` for the order's own,
`SupplementaryPaymentDeclined` for a supplement
([ADR-434](adr/ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md),
[ADR-435](adr/ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)).

The money is taken on the despatch, and not by the saga. Payments consumes
`ShipmentDispatched` on `payments-events` and captures the order's total,
and accepts `CapturePayment` on `payments-commands` from a caller that
takes less; the saga sends none. `PaymentCaptured` is its report, which the
BFF's projection keeps and Ordering marks the order by
([ADR-398](adr/ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)).
A capture the provider refuses for good is
`PaymentCaptureFailed`, which Ordering consumes on `ordering-commands` and
raises as a `capture_failed` review, since the saga waits on no capture. A
cancellation that finds the money taken refunds it
([ADR-257](adr/ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)).

A channel that charges in one step has taken the money before that. Payments
publishes `PaymentAuthorised` and `PaymentCaptured` together for it, whether the
channel answered so at once or reported it once the customer had paid, and the
despatch takes nothing more
([ADR-387](adr/ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)).

A channel of the kind `on-delivery` holds nothing and is captured by neither of
those. `PaymentAuthorised` carries `OnDelivery` for it, optional and false where
it is absent, the saga confirms the order as for any other, and the BFF's
projection keeps no authorised amount. The collection is the channel's signed
notification, with the order's id as its reference. Less than was due publishes
`PaymentCaptureFailed` beside `PaymentCaptured`, and a refusal
`PaymentCaptureFailed` alone. A cancellation ends and voids nothing there: money
collected after it publishes `PaymentReportedAfterCancellation` beside
`PaymentCaptured`, and no worker returns it
([ADR-271](adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).

A refund has an id of its own, and an order may have several. Payments accepts
`RefundPayment` on `payments-commands`, and an operator's `POST
/v1/payments/{orderId}/refunds`, for a captured payment's money in full or in
part; the saga sends none. `PaymentRefunded` is published once for each refund
that succeeds, with that refund's amount, and the BFF's projection keeps each
one that names no `EndedAttempt` and reads their sum. A refund its provider
fails is `PaymentRefundFailed`, which Ordering consumes on `ordering-commands`
and raises as a `refund_failed` review
([ADR-258](adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
A refund may name the order's lines it is for, which Payments passes on in
`PaymentRefunded` and holds to no order, and that event and `PaymentCaptured`
name the payment's channel
([ADR-361](adr/ADR-361-a-capture-and-a-refund-name-their-channel-and-a-refund-may-name-its-orders-lines-2495.md)).
A capture some of which goes back at once says how much, and Receipts' sale
receipt waits for that refund
([ADR-399](adr/ADR-399-a-capture-says-how-much-of-it-goes-back-at-once-and-a-sale-receipt-waits-for-it-3074-amending-adr-354.md)).
It waits too for the capture of every supplement `OrderPacked` names, which are
those Ordering applied
([ADR-411](adr/ADR-411-a-packing-names-the-supplements-paid-for-its-order-and-a-sale-receipt-waits-for-each-capture-3114.md)).

An order may have a second payment and more, each a supplement its customer
agreed to in accepting a proposal, and numbered from one. Payments reads
`OrderAmendmentAccepted` and `OrderAmendmentClosed` on
`payments-amendment-events`, accepts `AuthoriseSupplementaryPayment` on
`payments-commands`, and answers it with `SupplementaryPaymentAuthorised` or
`SupplementaryPaymentDeclined`, which are Ordering's to read and never the
saga's. A supplement counts once `OrderAmended` names it as applied: the
despatch then captures it beside the first payment, or the amendment does where
Payments has recorded the despatch already
([ADR-373](adr/ADR-373-payments-records-the-despatch-and-an-amendment-after-it-has-its-supplement-captured-2873.md)).
A cancellation ends each. A capture and a refund are published as the first
payment's are, with a `Sequence` where they are another's, and a supplement
ended while it waits is a
`SupplementaryPaymentDeclined`. One due on delivery has its sequence after the
order's id in its reference. The BFF's projection keeps an order's first capture
alone
([ADR-372](adr/ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)).
`SupplementRequest`, in `Ordering.Infrastructure/Messaging`, sends the command
when a customer accepts a proposal above the amount held, which Ordering makes
only where `OrderAmendmentOptions.SupplementaryPayments` is on
([ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)),
or one a capture's report put above it since
([ADR-398](adr/ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)).

An order's first payment may be attempted again while it is unpaid, at a new amount. Payments accepts
`EndPaymentAttempt` on `payments-commands`, asks the provider whether the attempt was paid, and answers
`PaymentAttemptEnded` once nothing of it is held. The next attempt's amounts come in `OrderRepriced`, on
`payments-amendment-events`, and `AuthorisePayment` then names the attempt it asks for, which waits for both. An attempt
that was paid is kept, and `PaymentAuthorised` is the answer. An ended one publishes no decline, and money found for it
later goes back without the review a cancelled order's raises. A later attempt due on delivery has `-a` and its number
after the order's id in its reference
([ADR-413](adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)).
The refund that returns such money names the attempt in `EndedAttempt`, on `PaymentRefunded` and `PaymentRefundFailed`.

An unpaid order's price is held until the `PriceHeldUntil` of its `OrderPlaced`, which `OrderPriceHoldExtended` moves
while the price stands. `OrderPriceProposed` puts a changed one to the buyer, `OrderPriceProposalClosed` says how that
ended, and `OrderRepriced` brings the prices the order then has. `Web.Bff` consumes the four on `bff-amendment-events`
([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
`OrderPlaced` states no `PriceHeldUntil` unless the hold is on
([ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)).

Three commands make `Order` decide what becomes of the price: `CheckHeldPrices` once the deadline has passed, which
extends the hold, cancels the order as a payment timeout where its limit leaves no time to, or publishes
`OrderPricesMoved`; `RepriceOrder` once the payment at the old price has ended, which
applies the current prices, proposes them, or cancels the order where it can do neither; and `ExpirePriceWait` once
nobody has answered in time. Each is a no-op for an order that is paid or has no hold, and for any
attempt but the order's own, or for `RepriceOrder` the one after it
([ADR-420](adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)).

The saga sends the first of them when the hold ends. `OrderPriceHoldExtended` moves its wait to the new deadline, and it
sends `AuthorisePayment` again for the attempt under way, which Payments acknowledges and does not start twice.
No answer ends the order as a payment timeout does
([ADR-425](adr/ADR-425-the-saga-waits-for-a-payment-until-the-orders-price-is-no-longer-held-3195.md)).

On `OrderPricesMoved` it sends Payments `EndPaymentAttempt`, and on `PaymentAttemptEnded` sends the order
`RepriceOrder` for the next attempt. `OrderPriceProposed` moves its wait to the end of the customer's time, at which it
sends `ExpirePriceWait`. `OrderRepriced` has it send `AuthorisePayment` for the new attempt and amount. A verdict from
the first attempt, where the customer paid it after all, is taken at the held price
([ADR-428](adr/ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)).

Receipts' worker asks the fiscal channel for each receipt that is due, and
publishes `ReceiptIssued` once there is one. Notifications tells the customer,
and the BFF shows on the order when its newest receipt was issued
([ADR-366](adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)).
One the channel or Receipts itself refuses, or the channel never answers for, is
`ReceiptFailed`, which Ordering consumes on `ordering-commands` and raises as a
`receipt_failed` review
([ADR-357](adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
Where a deployment has several fiscal channels, the sale's payment channel says
which, and its refunds follow it
([ADR-363](adr/ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)).

An order's consumer for `StockReserved` records it on the aggregate by
dispatching a command, and `Order.ConfirmStock` is the transition it asks for,
which also writes on each line the location that holds it
([ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)).
`OrderStockConfirmedDomainEvent` is local-only, so its one row is the Local
one `OrderSummaries` earns ([§6.6](06-cqrs.md)).

### E.5.4 The synchronous hops

| Hop | Caller | Callee | Registered and sized in |
|---|---|---|---|
| Pricing | `Web.Bff` | Catalog, `pricing.proto` | `src/BFF/Web.Bff/PricingHop.cs` |
| Device registration and preferences | `Web.Bff` | Notifications.Api, `devices.proto` and `preferences.proto` | `src/BFF/Web.Bff/NotificationsHop.cs` |
| Stock availability, for the assistant's `get_stock`, off every request path | `Web.Bff` | Inventory.Api, `stock.proto` | `src/BFF/Web.Bff/StockHop.cs`, sized in `AssistantHop.cs` ([ADR-154](adr/ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md)) |
| Regular purchases, for the assistant's `list_regular_purchases`, off every request path, and for the request that opens a [fridge scan](#e623-the-fridge-scan) | `Web.Bff` | Ordering, `regular_purchases.proto` | `src/BFF/Web.Bff/RegularPurchasesHop.cs`, sized in `AssistantHop.cs` ([ADR-365](adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)) |
| Delivery address | Shipping's worker, and a fulfilment service outside the platform, which sizes its own hop ([ADR-344](adr/ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)) | Ordering, `delivery_addresses.proto` | `Shipping.Infrastructure/Addresses/AddressHop.cs` |
| Contact | Notifications' worker | Keycloak's admin API | `Notifications.Infrastructure/Contacts/ContactHop.cs` |
| Payment provider, one hop per channel ([ADR-234](adr/ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)) | Payments' consumers | the channel's provider, over [the neutral protocol](../protocols/README.md) | `Payments.Infrastructure/Provider/ProviderHop.cs`; a channel collected on delivery has no hop (ADR-271) |
| Carrier ([ADR-275](adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)) | Shipping's worker | the carrier, over [the neutral protocol](../protocols/README.md) | `Shipping.Infrastructure/Carrier/CarrierHop.cs` |
| Fiscal channel ([ADR-357](adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)) | Receipts' worker, in its API host | the channel, over [the neutral protocol](../protocols/README.md) | `Receipts.Infrastructure/Fiscal/FiscalHop.cs` |
| ERP connector, where a deployment names one ([ADR-367](adr/ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md)) | Exchange's two workers, in its API host | the connector, over [the neutral protocol](../protocols/README.md) | `Exchange.Infrastructure/Erp/ErpHop.cs` |
| The catalogue and stock imports, where a deployment names a connector ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)) | Exchange's import worker, in its API host, and its export worker for which locations an ERP counts ([ADR-370](adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)) | Catalog and Inventory, over HTTP and not gRPC, and Inventory alone for the second | `Exchange.Infrastructure/Neighbours/NeighbourHop.cs` |
| Pricing service, where a deployment names one ([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)) | Ordering, on the request of a quote, an order or a cart ([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)), and its worker that ends a reservation ([ADR-352](adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)) | the pricing service, over [the neutral protocol](../protocols/README.md) | `Ordering.Infrastructure/Pricing/ExternalPricingHop.cs` |
| Mail relay | Notifications' worker | the relay | `Notifications.Infrastructure/Mail/MailHop.cs` |
| SMS provider ([ADR-270](adr/ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)) | Notifications' worker | the provider, over [the neutral protocol](../protocols/README.md), and a second to fall back to on the same figures ([ADR-296](adr/ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)) | `Notifications.Infrastructure/Sms/SmsHop.cs` |
| SMS provider, for a sign-in code ([ADR-303](adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)) | Keycloak's telephone sign-in, on the page's request | the provider, over [the neutral protocol](../protocols/README.md), and never a second | `deploy/keycloak/phone-sign-in/src/main/java/blueprint/phonesignin/SmsSender.java`, sized by the `sms-timeout` provider option |
| FCM | Notifications' worker | FCM, and Google's token endpoint | `Notifications.Infrastructure/Push/FcmHop.cs` |
| APNs | Notifications' worker | APNs | `Notifications.Infrastructure/Push/ApnsHop.cs` |
| Model provider | `Web.Bff`'s assistant turn, its status route's cached probe, and a frame of its fridge scan, which a request waits on ([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)); off by default | the AI assistant's provider | `src/BFF/Web.Bff/Assistant/AnthropicProviderFactory.cs`, the SDK's own client ([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)) |

Catalog owns `pricing.proto` in `Catalog.Api/Protos`, and `Web.Bff` links it;
Inventory owns `stock.proto` in `Inventory.Api/Protos`, which `Web.Bff` links on
`AssistantHop`'s numbers and calls under its client credentials, answering
whether a product is in stock and never how many; Notifications owns
`devices.proto` and `preferences.proto` in `Notifications.Api/Protos`, and
`Web.Bff` links both too, one gRPC client each on the one hop's numbers;
Ordering owns `regular_purchases.proto` in `Ordering.Api/Protos`, which
`Web.Bff` links on `AssistantHop`'s numbers and calls under the token of the
customer whose turn or scan it is. The command path never calls Catalog: it
reads Ordering's price projection. The deepest chains on a request path are
`Client → Gateway → BFF → Catalog` and
`Client → Gateway → BFF → Notifications.Api`, with
`Client → Gateway → BFF → Ordering` for the request that opens a
[fridge scan](#e623-the-fridge-scan) where one is turned on, and no callee
calls anybody, beside `Client → Gateway → Ordering → the pricing service` where
one is named; the stock read and a turn's read of the regular purchases run
inside an assistant turn and are on no request path. The registration and the
preferences carry the caller's own token and no client credentials
([ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md),
[ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)). The two worker reads of the address and the contact are
[ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s,
the contact only for a verified email
([ADR-086](adr/ADR-086-an-unverified-email-is-no-contact.md)) or, while an
SMS provider is named, a verified number
([ADR-313](adr/ADR-313-a-proved-number-is-a-contact-alone-while-an-sms-provider-is-named-2506-amending-adr-052-adr-086-and-adr-270.md)),
and they spend
no hop of the budget. Shipping cannot function without a delivery address, and
`OrderPacked`, the event its shipment is created on, carries none
([ADR-035](adr/ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)),
which is why the worker reads it from Ordering. The read answers the order's
delivery details beside its five parts, Shipping keeps them in its row and
deletes them with it, and the carrier's booking carries them
([ADR-290](adr/ADR-290-shipping-reads-an-orders-delivery-details-keeps-them-with-its-address-and-hands-them-to-the-carrier-2580.md)).
The one consumer call granted is Payments' provider call
([ADR-070](adr/ADR-070-payments-calls-its-provider-inside-its-consumers.md)),
and `ProviderChannelRedelivery` in `Payments.Infrastructure/Messaging` holds
back a channel's messages while its circuit is open
([ADR-247](adr/ADR-247-a-provider-channel-whose-circuit-is-open-holds-back-its-own-messages-and-no-payments-endpoint-stops.md)). The call that opens a
payment is made between two units of work, with neither a transaction nor the
order's lock held, and the voids and refunds inside one
([ADR-235](adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)). Catalog's `Money` refuses a
negative amount, which the BFF's quote does not rely on. The consumer-driven
contract's two suites are `tests/Web.Bff.Tests` (`PricingContractTests`,
`CustomerProposalToolTests`) and Catalog's `PricingContractVerificationTests`,
and the stock hop of
[ADR-154](adr/ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md)
has a pair of its own: `tests/Web.Bff.Tests` (`StockContractTests`,
`CustomerStockToolTests`, `ResilienceHierarchyTests`) and Inventory's
`StockContractVerificationTests`. So has the regular purchases' hop of
[ADR-365](adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md):
`CustomerRegularPurchasesToolTests` and `ResilienceHierarchyTests`, and
Ordering's `RegularPurchasesContractVerificationTests`.

The two push hops are registered for each platform an app names, and
`PushSendWorker` calls them, one delivery a call; an unregistered answer, or
FCM's that the token is malformed, deletes the device row in the transaction
that ends the delivery, and one that it is invalid keeps the row
([ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md),
[ADR-121](adr/ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md),
[ADR-388](adr/ADR-388-a-malformed-push-token-is-its-own-fault-and-a-rejected-message-is-not-the-providers-2998.md)).
A rejected message is no failure to either breaker, and its delivery ends
after a few attempts (ADR-388).
Each is a third party behind its own breaker, so one provider's
outage parks its own platform and neither mail nor the other provider. The SMS
hop is registered while a provider is named, and `SendWorker` calls it; its
breaker parks SMS notices alone, as the relay's parks mail. `SmsReceiptWorker`
reads each accepted text's status over the same hop until the status or its
horizon ends it, and the breaker parks those reads too
([ADR-294](adr/ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)).
A second provider named beside the first has the same hop behind a breaker
of its own, which parks only the texts handed to it; a text the first
reports failed is handed to it, and a refusal or a fault is not
([ADR-296](adr/ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)).

### E.5.5 The retry ladders

Every service has a `RetryPolicy` in `*.Infrastructure/Messaging`; the values
are each file's. In Ordering the ladder applies to every receive endpoint its
own `DependencyInjection` declares, its two command queues adding the
`ContractMappingException` exclusion and `ordering-fulfilment-saga` swapping the
in-memory outbox for MassTransit's. Inventory's applies to every endpoint its
own `DependencyInjection` declares, and Catalog's to `catalog-inventory-events`.
§9.6's confirmation wait has to clear Ordering's ladder and no other.

### E.5.6 The workers that claim their own rows

Shipping's `FulfilmentWorker` starts its pass as a child of the trace that
stamped the shipment, when it is recorded and again when its cancellation is
requested, so the booking or the carrier's cancellation sits in the packing
or cancelling trace, the packing's being the confirming one while the packing
step is off
([ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md));
its `TrackingWorker` links instead of parenting, because
it repeats for the shipment's whole life, and the despatch a poll stages
travels in the poll's trace, one link from the order's. Notifications'
`SendWorker` runs a notice's send, and `SmsReceiptWorker` a text's status read,
as a child of the trace that stamped the notice at intake, its `PushSendWorker`
runs a push as a child of the one that wrote the delivery, and Receipts'
`ReceiptIssuer` asks for a receipt as a child of the trace
it fell due in. Ordering's `ReservationWorker` commits or releases a pricing
reservation as a child of the placement's trace, which `ReservationLedger`
stamps when it opens the row: whatever confirms or cancels the order writes no
row here
([ADR-352](adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)),
so a cancellation asked for in a trace of its own is not the one the release
joins. Each reads `StagedTrace` and maps `StagedTraceColumns` in
`Common.Infrastructure/Tracing`.

Payments' `ReconciliationWorker` does the same, and links as the tracking pass
does, because the checks of an accepted refund have no age to give up at.
`PaymentsDbContext` stamps the intent at every write that makes a check owed:
when it is opened, when a refund its provider only accepted finds none owed,
when it is reported paid after a cancellation, and when an attempt is ended
before Start was answered. A check that ends clears nothing,
so the stamp stays the last one that asked.

Shipping's two passes start on their ticks, `CarrierPacingOptions`'
`FulfilmentTick` and `TrackingTick`, and at a commit that leaves them a row
due at once: the fulfilment pass when a shipment is recorded or a booked
one's cancellation is requested, the tracking pass when a booking schedules
a shipment's first poll. A pass that claimed a row closes the wake until the
next tick, whatever became of the row, so the carrier is still pressed at a
batch a tick and a failing one is asked no more often; a pass that claimed
nothing leaves it open
([ADR-233](adr/ADR-233-a-commit-that-leaves-a-carrier-pass-a-row-wakes-it-and-a-pass-that-claimed-is-its-ticks-allowance-adding-to-adr-228-and-adr-157.md)).

## E.6 §10 and §11: the gateway routes and the identity realms

### E.6.1 The gateway routes

The route file is the `ReverseProxy` section of
`src/Gateway/Gateway.Api/appsettings.json`, and it is the owner of the list;
this section says only what the chapter's rules were drawn from. Its
routes, by cluster and policy:

| Route | Cluster | Policy | Matches |
|---|---|---|---|
| `catalog-public` | `catalog` | `anonymous` | `GET /api/v1/catalog/{**catch-all}` |
| `catalog-write` | `catalog` | `authenticated` | `POST` and `PUT` on the same path |
| `catalog-own` | `catalog` | `authenticated` | `GET /api/v1/catalog/products/mine/{**catch-all}` |
| `ordering` | `ordering` | `authenticated` | `/api/v1/orders/{**catch-all}` |
| `ordering-cart` | `ordering` | `authenticated` | `/api/v1/cart/{**catch-all}` |
| `ordering-visitor-cart` | `ordering` | `anonymous` | `GET`, `PUT` and `DELETE` on `/api/v1/visitor-cart/{**catch-all}` |
| `ordering-visitor-cart-open` | `ordering` | `anonymous`, under the limiter `visitor-cart` | `POST /api/v1/visitor-cart` |
| `ordering-visitor-cart-terms` | `ordering` | `anonymous`, under the limiter `visitor-cart-terms` | `PUT /api/v1/visitor-cart/terms` |
| `ordering-shared-cart` | `ordering` | `anonymous` | `GET /api/v1/shared-cart` |
| `ordering-packing` | `ordering` | `orders:fulfil` | `/api/v1/packing/{**catch-all}` |
| `inventory-admin` | `inventory` | `inventory:admin` | `/api/v1/inventory/{**catch-all}` |
| `payments-admin` | `payments` | `payments:admin` | `GET /api/v1/payments/{**catch-all}` |
| `payments-action` | `payments` | `authenticated` | `GET /api/v1/payments/{orderId}/action` |
| `payments-channels` | `payments` | `authenticated` | `GET /api/v1/payments/channels` |
| `payments-refund` | `payments` | `payments:admin` | `POST /api/v1/payments/{orderId:guid}/refunds` |
| `privacy-erase` | `privacy` | `privacy:erase` | `/api/v1/privacy/{**catch-all}` |
| `privacy-own` | `privacy` | `authenticated` | `POST /api/v1/privacy/erasure-requests/mine` |
| `receipts` | `receipts` | `authenticated` | `GET /api/v1/receipts/{orderId}` |
| `exchange-admin` | `exchange` | `exchange:admin` | `/api/v1/exchange/{**catch-all}` |
| `web-bff` | `web-bff` | `authenticated` | `/bff/v1/{**catch-all}` |
| `web-bff-assistant` | `web-bff-assistant` | `authenticated` | `/bff/v1/assistant/{**catch-all}` |

**Catalog's one-product read is served by the public catch-all**, under
`anonymous`, so a product's deep link needs no route of its own. The Catalog
`GET`s it must not serve are a seller's own list and own product, which name a
caller: `catalog-own` matches their path, the bare `mine` included, and holds
them to `authenticated`
([ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
[ADR-283](adr/ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
**Catalog's write side is `catalog-write`**: the endpoint still requires
`catalog:write`, or `catalog:admin` for a category and for the operator's
suspension, and the route's `authenticated` is the edge's coarser check. Its
path matches Catalog's imports too, as `catalog-public`'s matches their one
`GET`, and the endpoints' own `catalog:import`, not the edge, refuses a person
([ADR-362](adr/ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)).
**One write under Payments is the gateway's**, an operator's refund:
`payments-refund` matches that one path for `POST`
([ADR-258](adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
`payments-admin` matches `GET` alone, so the notification ingress, which a
channel calls on Payments' own host, is not reachable from the edge
([ADR-241](adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
**The action of a pending payment is `payments-action`**, which a customer may
reach, since `payments:admin` is staff's; Payments answers only the customer
the order's record names
([ADR-235](adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)).
**The channels an order may name are `payments-channels`**, the one other Payments path a customer may reach. Payments
answers every signed-in caller alike, with each offered channel's `name`, `isDefault` and `onDelivery`
([ADR-434](adr/ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md),
[ADR-435](adr/ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)).

**An order's receipts are `receipts`**, on the same terms: `receipts:admin` is
nobody's by default, so the edge asks for a signed-in caller and Receipts
decides whose order it is
([ADR-366](adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)).

**A customer's own erasure request is `privacy-own`**, on the same terms and
the one Privacy path a customer may reach. It carries no order and no id to
check: Privacy takes the subject from the token
([ADR-374](adr/ADR-374-a-signed-in-customer-raises-their-own-erasure-request-2897-amending-adr-058-adr-092-and-adr-095.md)).

**The BFF makes two synchronous calls on a request path, to Catalog and to
Notifications.Api**, and a third, to Ordering, for the request that opens a
[fridge scan](#e623-the-fridge-scan) where a deployment turns that on
([§2.2](02-architecture-at-a-glance.md), [§9.7](09-messaging.md),
[ADR-017](adr/ADR-017-one-synchronous-hop.md)), each its own request's one
hop, so those are the hops whose request the correlation ID crosses. The
assistant's stock read to Inventory.Api, and its read of the regular purchases
from Ordering for a turn, are made off any request, and
`CorrelationIdHandler` is registered on each all the same, sending an ID only
when a request is there to supply one
([ADR-154](adr/ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md),
[ADR-365](adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)).

### E.6.2 Error catalogue and refusals

**Ordering's error catalogue** is
`src/Services/Ordering/Ordering.Application/Orders/OrderErrors.cs`, one static
class in which every `Error` the service returns is built. Excerpted:

```csharp
namespace Ordering.Application.Orders;

/// <summary>Every <see cref="Error"/> the service returns is built here, so <c>Code</c> is a closed set.</summary>
/// <remarks><c>Code</c> is a metric dimension, so no id or count goes in one (§10.5).</remarks>
public static class OrderErrors
{
    public static readonly Error NotFound =
        Error.NotFound("order.not_found", "No order with that id.");

    /// <summary>For <c>Delivered</c> as well as <c>Shipped</c>; one code, being a §9.8 dimension.</summary>
    public static readonly Error AlreadyShipped =
        Error.Rule(
            "order.already_shipped",
            "An order that has already shipped cannot be cancelled; raise a return instead.");

    // 422, not 400: the request was well-formed and the validator passed it.
    // The products are unpriceable, which is a fact about this service's state
    // and not something the caller phrased wrongly.
    public static Error ProductsUnavailable(IReadOnlyList<ProductId> missing) =>
        Error.Rule(
            "order.products_unavailable",
            $"No price for {missing.Count} product(s): {Named(missing)}.",
            Products(missing));
}
```

`ProductsUnavailable` is the shape to copy: one code, a description that varies,
and the ids it is about under a member. `AlreadyShipped` answers a delivered
order as well as a shipped one, so its description is worded to be true of both.

**Privacy's lock refusal** is `ErasureLockNotTakenException`, thrown by
`ErasureRequestRepository.TakeLockAsync`, answered 503 with `Retry-After` and
`code` `erasure_request.busy` by `ErasureLockNotTakenExceptionHandler`.

**Ordering's lock refusal** is `CustomerLockNotTakenException`, thrown by
`PersonalDataErasureRepository.LockSubjectAsync`, answered 503 with
`Retry-After` and `code` `order.customer_busy` by
`CustomerLockNotTakenExceptionHandler`. The lock is the customer's, taken by
a placement, a change of the cart or of the regular purchases, a reminder that
one is running out, each step of a cart's sharing and an erasure alike
([ADR-137](adr/ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md),
[ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md),
[ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md),
[ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md),
[ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)).
They are the only two services that take such a lock.

A caller whose own requests already fill `CustomerLockQueue` is refused without
waiting, with the same header and `code` under a 429
([ADR-430](adr/ADR-430-a-customer-has-a-bounded-number-of-requests-waiting-for-their-lock-3014-amending-adr-137.md)).

### E.6.3 Notice mail correlation

Notifications' send worker puts the originating event's `CorrelationId` on
every message it hands the relay, as `SmtpMailChannel.CorrelationIdHeader` in
`Notifications.Infrastructure`, `X-Correlation-Id`. A test holds it equal to
`CorrelationIdExtensions.Header`, because the project that speaks SMTP does not
reference `Common.Web`.

### E.6.4 The buyer order read

The chapters name services by role. In the reference domain **the order
service is Ordering, the product service is Catalog, the payment service is
Payments, the stock service is Inventory, the shipping service is Shipping,
the notification service is Notifications and the privacy service is
Privacy**.

Shipping's spec, written against [E.6.10](#e610-the-buyers-order-read)'s
contract, is `docs/superpowers/specs/2026-09-22-shipping-service-design.md`; the
events it publishes are those of [E.5.1](#e51-the-contracts), and E.6.10 states
what that settles for the buyer's read.

### E.6.5 Permissions and policies

Each service's permission constants are one class at its composition root; the
code is the owner of the strings, and this section the owner of the reasons.

| Service | Constants | Why this set |
|---|---|---|
| Ordering | `orders:write`, `orders:cancel`, `orders:delivery-address`, `orders:saga-read`, `orders:list`, `orders:fulfil` | There is no `orders:read`, because a buyer's own order is the BFF's to show; `orders:saga-read` is staff's, since the saga instance holds no customer (ADR-028) to check a caller against, and so is `orders:list`, which opens every customer's orders ([E.6.15](#e615-the-staff-order-list)); `orders:fulfil` is for whoever packs, opens no customer, and is registered at the gateway as well ([E.6.16](#e616-the-packing-workspace)); a buyer answers a proposal under `orders:write`, since what they accept they buy |
| Catalog | `catalog:write`, `catalog:admin`, `catalog:import` | Its listing is anonymous (§10.2), so there is no `catalog:read`; `catalog:admin` is the operator's, who keeps the one category tree every seller places products in ([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)) and sets the operator's suspension on any seller's product, with no ownership check ([ADR-301](adr/ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)); `catalog:import` is for the service that reads another system's catalogue, which calls Catalog directly and names the seller, and no person holds it ([ADR-362](adr/ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)) |
| Inventory | `inventory:admin`, `inventory:import` | `inventory:admin` is registered at the gateway as well (§10.2); `inventory:import` is for the service that reads another system's figures, which calls Inventory directly, and no person holds it ([ADR-332](adr/ADR-332-an-external-locations-figures-are-an-imports-whose-final-page-settles-the-sales-they-count-2497.md)) |
| Payments | `payments:admin` | Registered at the gateway as well (§10.2) |
| Privacy | `privacy:erase` | Registered at the gateway as well (§10.2); staff's, over a subject they name, since a customer asks for their own erasure with no permission ([ADR-374](adr/ADR-374-a-signed-in-customer-raises-their-own-erasure-request-2897-amending-adr-058-adr-092-and-adr-095.md)) |
| Receipts | `receipts:admin` | Read inside the one route and never a policy, since that route serves an order's own customer, who holds none; it opens any order's receipts and says why one was refused ([ADR-366](adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)) |
| Exchange | `exchange:admin` | Registered at the gateway as well (§10.2); staff's, over routes that name no customer ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)) |

The gateway's own five are `GatewayPermissions` in `Gateway.Api`, and its
`Program.cs` registers one policy for each.

Ordering's registration, in `src/Services/Ordering/Ordering.Api/Program.cs`:

```csharp
// RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4). No orders:admin policy and no
// orders:personal-data one: each is a claim its handler reads.
builder.Services
    .AddAuthorizationBuilder()
    .AddPolicy(OrderingPermissions.Write, p => p.RequirePermission(OrderingPermissions.Write))
    .AddPolicy(OrderingPermissions.Cancel, p => p.RequirePermission(OrderingPermissions.Cancel))
    .AddPolicy(OrderingPermissions.DeliveryAddress, p => p.RequirePermission(OrderingPermissions.DeliveryAddress))
    .AddPolicy(OrderingPermissions.SagaRead, p => p.RequirePermission(OrderingPermissions.SagaRead))
    .AddPolicy(OrderingPermissions.List, p => p.RequirePermission(OrderingPermissions.List))
    .AddPolicy(OrderingPermissions.Fulfil, p => p.RequirePermission(OrderingPermissions.Fulfil));
```

Ordering's constants are
`src/Services/Ordering/Ordering.Api/OrderingPermissions.cs`:

```csharp
public static class OrderingPermissions
{
    public const string Write = "orders:write";
    public const string Cancel = "orders:cancel";
    public const string DeliveryAddress = "orders:delivery-address";
    public const string SagaRead = "orders:saga-read";
    public const string List = "orders:list";
    public const string Fulfil = "orders:fulfil";
}
```

Two claims are in neither. `orders:admin` is checked by `CancelOrderHandler`
against a loaded aggregate, and `orders:personal-data` by `GetOrdersHandler`,
where it decides whether an order on the list shows its buyer.
`GrantablePermissionTests` sits in `Gateway.Api.Tests`,
`Catalog.Api.Tests`, `Ordering.Api.Tests`, `Inventory.Api.Tests`,
`Payments.Api.Tests`, `Privacy.Api.Tests`, `Receipts.Api.Tests` and
`Exchange.Api.Tests`.

### E.6.6 The cancel walk-through

§11.4 quotes four samples, all Ordering's:

| Sample | File |
|---|---|
| The cancel endpoint, and `CancelOrderRequest` at the foot of the same file | `src/Services/Ordering/Ordering.Api/Endpoints/OrderEndpoints.cs` |
| `CancelOrderCommand` and `CommandOrigin` | `src/Services/Ordering/Ordering.Application/Orders/CancelOrder/CancelOrderCommand.cs` |
| `CancellationReasons`, and `CancellationOrigins` beside it | `src/Services/Ordering/Ordering.Application/Orders/CancellationReasons.cs` |
| The body of `CancelOrderHandler.HandleAsync` | `src/Services/Ordering/Ordering.Application/Orders/CancelOrder/CancelOrderHandler.cs` |

A sibling service sending a cancel code Ordering does not know is a deployment
problem: the message mapper throws `ContractMappingException`, which §9.4's
retry policy ignores.

### E.6.7 Payer resolution

[ADR-028](adr/ADR-028-a-money-movement-command-carries-no-subject.md) in the
reference domain:

- **Payments resolves the payer from the `OrderPlaced` it consumes**
  ([§3.2](03-bounded-contexts.md)), so §9.6's `AuthorisePayment` carries no
  `CustomerId`. Its record holds the payer as well as the total.
- **Publishing the command is scoped**: `payments-commands` is writable by the
  services whose own source addresses it
  ([ADR-036](adr/ADR-036-the-broker-has-a-per-service-identity.md)).
- **Forging the seeding `OrderPlaced`** needs, between services, `write` on
  `Common.Contracts.Ordering.V2:OrderPlaced`, which only Ordering's account
  holds; the replay operator is outside that
  ([ADR-072](adr/ADR-072-a-person-replays-dead-letters-as-a-broker-account-of-its-own.md)).
  An event published there is one Ordering's own saga and Notifications both
  consume.

### E.6.8 The worker clients

Three hosts call out from a worker under a client of their own. Two are workers
([ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)):
Shipping's worker, whose `shipping-worker` client holds one role on
`commerce-api` because the address owner serves its read as a method, and
Notifications' worker, whose `notifications-worker` client holds `view-users` on
`realm-management` because the mailbox's owner is the realm itself. The third is
Exchange's API host, whose `exchange-api` client holds `catalog:import` and
`inventory:import`, and which asks for a token only where a deployment names a
connector
([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
Their rows in §11.5's table are the realm's settings.

The suite proving the BFF's, `shipping-worker`'s and `exchange-api`'s grants is
`Web.Bff.Tests`; `Shipping.Worker.Tests` does not start a Keycloak, and
`notifications-worker`'s grant is proved in `Notifications.Worker.Tests`
against a Keycloak of its own. The minimal host those tests call runs
`AddJwtAuthentication` and is not Catalog.

### E.6.9 Personal data erasure

The holders in the reference domain are Ordering, Notifications, Shipping,
Payments, Receipts and the BFF, and Privacy owns the request; the diagram in
§11.7 is this case, and this table is the owner of what each edge of it erases:

| Holder | Erases | Reports as |
|---|---|---|
| Ordering | `Orders.CustomerId` anonymised, address purged, `OrderSummaries.CustomerId` cleared, bar an order placed under the request, and the `Carts` row deleted whenever it was made (ADR-349), the `SharedCarts` rows they made and the `ReturnedCarts` rows they sent or were sent with it (ADR-355), the `RegularPurchases` rows with it, their `RunningOutReminders` row (ADR-364) and the `RegularPurchaseOptOuts` row bar one made under the request (ADR-353), under the customer's lock a placement also takes (ADR-099, ADR-137) | `ordering` |
| Notifications | ended `NotificationLog` and `PushDeliveries` rows anonymised, contacts, waiting notices, pending deliveries and `OrderRecords` deleted, the `DeviceAllowances` row deleted on every pass ([ADR-426](adr/ADR-426-a-customer-adds-a-bounded-number-of-new-installations-a-day-3014-amending-adr-117.md)), device rows cleared to their installation id and sequence ([ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)) and their key's hash ([ADR-225](adr/ADR-225-a-device-registration-moves-its-row-only-under-the-installations-key-2166-item-6.md)), keeping the last-seen time the retention pass deletes them by ([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)), consent journal entries anonymised, keeping their topic, channel, opt-in, times, client and chain as the evidence that the sends before the erasure were lawful ([ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)), bar an order placed under the request with its notices and deliveries, and a device row or entry written under it (ADR-099, ADR-138) | `notifications` |
| Shipping | `DeliveryAddresses` rows deleted (ADR-052), `Shipments.ErasedUnder` emptied (ADR-103), bar an order placed under the request ([ADR-140](adr/ADR-140-shippings-erasure-keeps-an-order-placed-under-its-request-1275-amending-adr-052.md)) | `shipping` |
| Payments | `PaymentOrders.CustomerId` anonymised and `PaymentOrders.ErasedUnder` emptied, bar an order placed under the request ([ADR-141](adr/ADR-141-payments-keeps-the-erasure-requests-an-order-was-placed-under-and-its-erasure-spares-that-order-1322-amending-adr-092.md)) | `payments` |
| Receipts | `Orders.CustomerId` anonymised and `Orders.ErasedUnder` emptied, bar an order placed under the request; the receipts are kept ([ADR-366](adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)) | `receipts` |
| The BFF | order ids recorded, the subject's `bff.Orders` rows and saved addresses deleted, bar one placed or saved under the request (ADR-098, ADR-099, ADR-107, ADR-135); an order whose event carries the empty customer id, as Ordering had anonymised it, is erased the same way | `bff` |

`PersonalDataDeleteRequested`, `PersonalDataDeleteCompleted` and
`PersonalDataDeleteClosed` are all in `Common.Contracts.Privacy.V1`. Privacy
publishes the request and accepts the completion as a command **sent** to its
queue by each holder
([ADR-094](adr/ADR-094-a-holder-reports-its-erasure-by-sending-to-privacys-queue-and-does-not-publish-it.md)),
and, from the release after every holder binds it, publishes the close, which
each holder stamps on its audit row to bound its check
([ADR-139](adr/ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md));
a request closed before that release, where Privacy may announce its close,
is told once an operator runs a republish of Privacy's migrator image
([ADR-143](adr/ADR-143-privacys-migrator-republishes-the-close-of-each-request-it-may-announce-on-adr-090s-gate-1300-amending-adr-090-and-adr-139.md)).
The holders that write from an event feed and so ask their own audit rows after
they write are the BFF's projection, Notifications' intake, Payments' intake,
Receipts' record of a packing and Shipping's fulfilment worker
([ADR-097](adr/ADR-097-a-holder-that-writes-from-a-feed-asks-its-own-erasure-rows-after-it-writes.md);
Payments' by [ADR-141](adr/ADR-141-payments-keeps-the-erasure-requests-an-order-was-placed-under-and-its-erasure-spares-that-order-1322-amending-adr-092.md)).
Privacy is a seventh service and its responder set is fixed when a request is
raised
([ADR-092](adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)),
and moves after that only by an operator's recorded amendment
([ADR-136](adr/ADR-136-an-operator-may-amend-an-unclosed-erasure-requests-responder-set-recorded-with-who-when-and-why-1177-amending-adr-092.md));
`OrderPacked`, on which Shipping creates its shipment, carries no postal address
although Shipping cannot act without one, which Shipping reads from its owner
instead (ADR-052).

Those are a customer's holders. No service of the reference domain keeps a
worker's data, so `Privacy:WorkerResponders` is empty, a request about a worker
is refused, and `WorkerPersonalDataDeleteRequested`, beside the other three in
`Common.Contracts.Privacy.V1`, has no consumer here
([ADR-276](adr/ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)).

### E.6.10 The buyer's order read

[ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)
decides where this read is served from: a projection `Web.Bff` owns, and no
synchronous call. What follows is its wire contract, which the one consumer
helped write and builds against.

Two routes, because a list and a detail answer different questions and §10.1's
rule is that the screen's question is the whole of the request (a third, the
detail's event stream, follows the fields):

| | Path |
|---|---|
| Client calls | `/bff/v1/orders?cursor=&limit=&locale=` |
| Gateway matches | `/bff/v1/{**catch-all}` |
| Gateway strips | `/bff` |
| Service receives | `/v1/orders` |
| Service maps | `MapGroup("/v1/orders")` |

The detail route is that group's `/{id:guid}`. Neither needs a gateway change,
the subject is the principal's, and an order another buyer owns answers 404 and
not 403, as cancel already does, all by
[§10.7](10-api-gateway.md#107-a-projection-read-and-its-event-stream). The
list's `limit` is clamped server-side to `OrderPage.MaxLimit`.

#### The status a buyer is shown

A closed vocabulary, for [§10.7](10-api-gateway.md#107-a-projection-read-and-its-event-stream)'s
reason.

| Status | Reached by |
|---|---|
| `placed` | `OrderPlaced` |
| `confirmed` | `OrderConfirmed` |
| `dispatched` | `ShipmentDispatched` |
| `cancelled` | `OrderCancelled`, below |
| `out_of_stock` | `OrderCancelled`, below |
| `declined` | `OrderCancelled`, below |
| `delivered` | `ShipmentDelivered` |

**The status is ranked, as §10.7 requires.** Rank rises as the table reads,
`placed` lowest and `delivered` highest, with the three `OrderCancelled` members
sharing one rank because one event decides between them; `BuyerStatus.Of` is
the order. `ShipmentDispatched` arriving before `OrderConfirmed` is ordinary
rather than exotic. §6.6 ranks `ordering.OrderSummaries`' status too, and no
comparison of timestamps would do here, as §10.7 says: four hosts mint them.

A cancellation therefore outranks a despatch, and the case is real rather
than defensive. `Order.Cancel` refuses once the order is `Shipped`, so an
`OrderCancelled` on the wire is proof the order was cancelled before Ordering
recorded the despatch, though the parcel may have left by then; §9.6's
compensation can still leave a `ShipmentDispatched` behind it, which is the
interleaving `MarkOrderShippedHandler` answers without shipping anything. Showing
the later event would tell a buyer their cancelled order is on its way.

##### Which cancellation a buyer is told about

**Keyed on `Origin` first and `Reason` second**, because `Reason` alone is
wrong. `Order.Cancel` records the origin and never checks it, and although the
cancel endpoint takes `customer_request` alone
([ADR-087](adr/ADR-087-a-caller-cancels-an-order-only-as-a-customer-request.md)),
an `OrderCancelled` recorded before that rule can pair a user origin with a
workflow code, and an error queue or a replay can still deliver one — and a
`Reason`-only map answers a buyer who cancelled with `payment_declined` by
telling them their card was refused.

| `Origin` | `Reason` | Status |
|---|---|---|
| `user` | any | `cancelled` |
| `workflow` | `out_of_stock`, `stock_timeout` | `out_of_stock` |
| `workflow` | `payment_declined`, `payment_timeout` | `declined` |
| `workflow` | `price_declined`, `price_unanswered` | `cancelled` |
| `workflow` | `customer_request` | `cancelled` |
| absent | any | `cancelled` |

`Origin` is optional and additive under §9.2: absent means the payload
predates the field, which an error queue or a replay can deliver at any time.
It reads as `cancelled` because that is the member that claims least — an
absent origin is no evidence that the platform refused anything, and
inventing a refusal is the harmful direction of a wrong guess.

The two collapses are the platform's distinctions rather than the buyer's:
stock that was never there, stock that did not answer in time and stock a
picking service did not find
([ADR-394](adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md))
are all `out_of_stock`, and an authorisation declined and one that timed out
are both `declined`. An order that ended because its buyer declined a new price,
or never answered it, is `cancelled`, since no card was refused
([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
A payment provider's own decline reasons never travel —
they are its codes and an open set (ADR-049) — so they stop at the service that
owns them.

**Neither the saga's states nor `OrderStatus` reaches the client**, and the
two do not agree with one another in any case (§9.6, §5.4). `AwaitingStock`,
`AwaitingPayment`, `EndingPayment` and `AwaitingPrice` are all `placed` to a
buyer, who sees a new price as a proposal and not as a status, and for the first
two it is also forced:
`OrderStockConfirmedDomainEvent` is not on the order service's publish
allow-list, so no consumer can tell them apart. `Compensating` has no buyer
meaning at all — what the buyer is owed is the outcome it works towards, and
that arrives as `OrderCancelled`.

> **`dispatched` and `delivered` are the shipping service's.** In the
> reference domain Shipping publishes both
> ([Appendix E.1.1](appendix-e-reference-domain.md#e11-32-the-service-responsibilities-table))
> and its spec is written against this contract
> ([Appendix E.6.4](appendix-e-reference-domain.md#e64-the-buyer-order-read)).

#### The fields both routes carry

- **`asOf`**, the BFF's own clock at the last write to this order's row. One
  value from one clock, which is what makes it well defined when several
  services feed the row; §10.7 states what it does and does not say, and the BFF
  has no write model to read a consistent status from the way §6.6's own remedy
  assumes. What a capture took is kept and returned by neither route, so it
  moves `asOf` only where it gives the payment its currency
  ([ADR-261](adr/ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)),
  and a proposal whose end arrived before it, which neither returns, moves it
  not at all, whether an amendment's or a price's.
- **`refunded`**, a flag and a timestamp beside the status rather than a
  member of it. A refund may follow a cancellation or a delivery, and an
  order may have several
  ([ADR-258](adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)),
  so a refund as a status would overwrite the `out_of_stock` and `declined`
  distinction the table above exists to draw, and a delivered order's own
  status. The timestamp is the first refund's and the amount their sum. A
  refund that names an `EndedAttempt` is none of the order's and changes neither
  ([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
- **`cancellable`**, a hint as §10.7 words it. Only the order service knows:
  the rule is `Order.Cancel`'s, and during the window between a despatch
  reaching the saga and reaching this queue the hint reads `true` while the
  command would answer 422, so the client keeps its `order.already_shipped`
  handling.
- **A timestamp per status reached**, so a timeline is drawn from facts rather
  than from arithmetic on the client. Every event named above carries
  `OccurredAt`. They come from four hosts, so they order a timeline a person
  reads and never a decision the code makes — the rank above is what decides.
- **Money as the server's numbers**, an amount and a currency per line and in
  total, as §10.7 requires. **An order no placed, confirmed or amended event
  has reached has no lines, and a null total unless it was re-priced**:
  `OrderCancelled` supplies the customer and nothing priced, and the row it
  created is shown as far as the projection knows it rather than hidden until it
  knows more. `OrderAmended`
  replaces the total and the lines, and only at a revision the row has not
  reached, as ADR-324 decides. `OrderRepriced` replaces the total and each
  line's price, and only while no amendment has.

The detail route adds each line's `lineId`, which a refund names the line by
([ADR-361](adr/ADR-361-a-capture-and-a-refund-name-their-channel-and-a-refund-may-name-its-orders-lines-2495.md))
and which is null on a line stored before the row kept it. It adds too the unit
price each line was placed with, last re-priced to or added at by an amendment,
the quantity it holds, as placed or as packed to at the order's last amendment, and beside it
the `unit` and the `orderedQuantity`, which an amendment leaves, and which is
zero on a line it added
([ADR-334](adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)). For the
order it adds `authorisationAmount`, the most the buyer may be charged without
paying a supplement they agreed to, as they placed it or as it was last
re-priced, and `packedAt`,
null until `OrderPacked` says the content is final; packing is no status, since
the vocabulary above is closed.
`receiptIssuedAt` is when Receipts recorded the order's newest fiscal receipt as
issued, null until there is one, and a client that sees it move reads the
receipts again. It is not that receipt's own `issuedAt`
([E.6.22](#e622-an-orders-receipts)). Each of
these but the quantity and the price is null where the row cannot say
([ADR-329](adr/ADR-329-the-buyers-order-detail-shows-what-was-ordered-the-unit-the-amount-to-authorise-and-when-it-was-packed-2488.md)).

**What the total is made of is there as `breakdown`**
([ADR-341](adr/ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md)):
`subtotal`, the lines at their unit prices, `discount`, what is off the lines
and the charges together, `chargesTotal`, `tax`, `pricesIncludeTax`, and
`charges`, each with its `kind`, `amount`, `discount`, `tax` and `taxRate`. The
total is the subtotal less the discount and with the charges, and with the tax
too where the prices do not include it. `kind` is the order service's open code,
so a client shows one it does not know under a name of its own. Each line adds
its `discount`, its `tax` and its `taxRate`, a fraction, while `lineTotal` stays
what the quantity costs at the unit price, before the discount and any tax added
to it. `breakdown` is null where the row cannot say what makes up the total
beside it, and so is each of the line's three, so a client that finds it null
shows the total alone and never a sum it would make itself. A `proposal` states
its total and no breakdown.

It adds too the payment outcome where there is one to give — an authorisation
or a refund. A declined payment has none: `PaymentDeclined` carries only a
reason that may not travel, so the order's own status is what says so. An
order paid on delivery has no authorisation: its `payment` is null until the
money is collected, and from then on is there with every member null until a
refund, since what a capture took is not returned
([ADR-271](adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)).

**A payment that waits on its customer is on the detail too**, as
`paymentAction`, its `kind` and `expiresAt`, while the order is `placed` and
no authorisation is recorded; the list does not carry it
([ADR-248](adr/ADR-248-a-payment-that-waits-on-its-customer-is-published-and-the-buyers-order-detail-carries-what-it-asks.md)).
It never carries the action's value: the client reads that from Payments'
action read, and compares `expiresAt` with its own clock, since the row does
not move when the action lapses. It is the order's first payment's alone, and of
that the live attempt's: once the order is re-priced, an earlier attempt's is
gone ([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).

**An unpaid order's price is held until `priceHeldUntil`, and a new one that
waits on the buyer is there as `priceProposal`**
([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
Each is null once the order has an authorisation or is no longer `placed`, and
for an order with no hold or no open question; the list carries neither. A
`priceProposal` is `proposalId`, `heldTotal` and `total`, what the order comes
to now and what it would, `heldAuthorisation` and `authorisation`, the most the
buyer may be charged at each, `expiresAt`, and `lines`, each line whose unit
price would change and no other: `lineId`, `productId`, `heldUnitPrice` and
`unitPrice`. It is no `proposal`: that one changes what a confirmed order holds, and this
one what an unpaid order costs. The buyer answers it as they do a `proposal`,
with the same statuses and errors, at
`POST /api/v1/orders/{id}/price-proposals/{proposalId}/accept` or `/decline`.
A decline cancels the order, and at `expiresAt` or later is refused with
`order.proposal_closed` as an acceptance is
([ADR-420](adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)).
A client hides it at `expiresAt`, as it does a `proposal`. Once the order is
re-priced its total, its lines' prices and its
`breakdown` are the new ones, but for the `charges`, `pricesIncludeTax` and
each line's `taxRate`, which stay those it was placed with.

**An amendment that waits on the buyer is there as `proposal`**, null where
none does; the list does not carry it
([ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)).
It is `proposalId`, `total`, what the order would come to, `proposedAt`,
`expiresAt` and `lines`, each line it would change and no other: `productId`,
`productName`, `unit`, the `currentQuantity` the order holds, zero for a
product it would add, the `quantity` it would hold, zero for one it would take
out, `unitPrice`, `lineTotal` at that quantity, and `replacesProductId`, the
product it is offered in place of, or null. The order's own lines and total do
not move until it is accepted. The buyer answers Ordering and not this host, at
`POST /api/v1/orders/{id}/proposals/{proposalId}/accept` or `/decline`, with
no body: 204, and 204 again for the same answer repeated, 404 for an order that
is not theirs or `order.proposal_not_found`, and a 422 `order.proposal_closed`
for one that has ended another way, or that is accepted at `expiresAt` or
later. `proposal` stays until its end reaches this projection, so a client
hides it at `expiresAt`, and one whose answer is refused reads the order again.

**A proposal the buyer accepted and has yet to pay for stays there, with a
`payment`**, which is null until then
([ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)):
`amount`, what the order would come to above what is held for it, `sequence`,
which of the order's payments it is, and `expiresAt`, when the proposal closes
unless it is paid. That, and no longer the proposal's own `expiresAt`, is when a
client hides it. What the buyer has to do is Payments' to say, at
`GET /api/v1/payments/{orderId}/action?sequence=`. Paid, the amendment is
applied and `proposal` is null; unpaid, it is null and the order is as it was.
The yes is not taken back: a decline is then `order.proposal_closed`.

**`productName` is nullable, and the null is not an edge case.** The name is
resolved on read from the product service's stream, not snapshotted with the
line, so a product published before this projection's queue was declared has
no name to resolve — the broker drops what no queue is bound for. §6.6
documents the same gap for `ordering.Products`, including its rebuild, which
in the reference domain is the product service's republish
([Appendix E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild)),
and that `PriceChanged` is no back door because it carries no name. Here the
consequence is softer than the order service's 422 and quieter for it:
a blank line in order history with no error anywhere, which is why the
contract names it rather than leaving a client to meet it.

**`productName` is in the caller's locale where the product has one.** Each
route, the stream included, takes an optional `locale`, a tag as the product
service spells it, and a line reads the name stored under that tag, else
under its language subtag, else the product's own; a rename reaches the
projection on a queue of its own and replaces every locale's name at once
([ADR-305](adr/ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)).

#### An order the projection cannot yet attribute

Both shipment events and the payment events ADR-051 lists carry an order id and
no customer, the payments by ADR-028's decision that a money movement carries no
subject, and so do `OrderAmended`, `ReceiptIssued`, the three events of a
proposal and the four that say what a held price became. `OrderPacked` may name
one, which is for Receipts and which this projection does not read (ADR-366).
They are attributed by joining to a row that
`OrderPlaced`, `OrderConfirmed` or `OrderCancelled` created, and §9.4 does not
promise that one did.

**§10.7's rule applies to both routes**: the projection inserts on a missing
row rather than dropping the event, and a row with no owner is never returned.
It stays invisible until an order-service event supplies the customer, and if
none ever arrives it stays invisible; §6.6 names the dropped event as a defect
that leaves an order reading one status for ever with no error anywhere.
ADR-051's rebuild replays the publishers' outboxes, so an order whose
`OrderPlaced` has aged out and whose `ShipmentDelivered` has not is exactly such
a row. RabbitMQ keeps
nothing a consumer has acknowledged, so the last copy of a delivered event is
its publisher's processed outbox row, kept for `RetentionPolicy.OutboxWindow`
(§9.4), and `tools/bff-replay` replays each of those rows to the queue of this
projection's that binds its event, and to no exchange.

> **What Shipping settled, and what it was not asked for.** In the reference
> domain ([Appendix E.6.4](appendix-e-reference-domain.md#e64-the-buyer-order-read))
> the shipment half of the detail route is as rich as Shipping's published
> events, and
> [E.5.1](appendix-e-reference-domain.md#e51-the-contracts) names two, and
> the payloads in `Common.Contracts.Shipping.V1` carry an order id and a
> tracking number between them.
> So a buyer sees despatch, delivery and a number to take to the carrier, and
> **no tracking feed**: Shipping publishes no tracking event, and the two
> milestones are the timeline (its spec, which E.6.4 names).
> What its spec was **not** asked for is a read endpoint — ADR-051 exists so
> that it is not, and E.1.1, §4.1, §13 and §15 all describe a Shipping that
> has none.

#### The order's event stream

[ADR-108](adr/ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md)
adds a third route to the group, for a client that would otherwise poll the
detail route: `GET /bff/v1/orders/{id}/events`. It answers `text/event-stream`,
with `Cache-Control: no-store` and `X-Accel-Buffering: no`, and
[§10.7](10-api-gateway.md#107-a-projection-read-and-its-event-stream) states
the rules it keeps. The names those rules use here:

- **`order` events.** `data` is the detail route's `OrderDetail`, byte for byte
  the shape it returns, and `id` is that row's `asOf`.
- **Heartbeat.** A comment line, `: keep-alive`, after
  `OrderEventStream.HeartbeatInterval` with nothing sent.
- **Reconnection.** The stream names `OrderEventStream.RetryAfter` in its
  `retry` field.
- **The stream ends by itself.** After `OrderEventStream.Lifetime`, which is
  inside `ServiceOptions.OperationTimeout`; at once on a delivered order, the
  one status nothing follows; and when the row is gone, as an erasure removes
  it.
- **The bound on open streams.** `OrderStreamPolicy.StreamsPerCustomer` a
  subject, past which the open is a 429 carrying
  `OrderStreamPolicy.TooManyStreamsCode`
  ([ADR-222](adr/ADR-222-the-buyers-order-event-streams-are-bounded-per-subject-by-a-concurrency-limit-2166-item-4.md)).

Each open stream reads its one row by key every `OrderEventStream.PollInterval`,
so an update reaches the client one interval after the projection writes it.

### E.6.11 The product image upload

[ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)
decides that the bytes of an image go from the client to an S3-compatible store
and through no service. What follows is the wire contract the consumer builds
against; [§10.8](10-api-gateway.md#108-a-client-supplied-file) states the rules
that make a client-supplied file safe to publish.

| | Path |
|---|---|
| Client calls | `POST /bff/v1/product-images` |
| Gateway matches | `/bff/v1/{**catch-all}` |
| Service receives | `/v1/product-images` |

It needs no gateway change, as §10.7 states. The caller is an authenticated
seller, holding the permission that publishing a product already requires
([§11.4](11-identity-authorization.md)); the seller is bound from the
principal, and the request names none.

**The request carries two values and the server chooses everything else.**
`contentType` is one of `image/jpeg`, `image/png` and `image/webp`, a closed
list in which SVG is deliberately absent: an SVG is a document that can carry
script. `sizeBytes` is at most 5 MiB. A value outside either answers §10.5's
validation 400.

**The response is the URL and what the client must send with it:**

| Field | Meaning |
|---|---|
| `uploadUrl` | A pre-signed `PUT` for one key, expiring after five minutes |
| `headers` | The `Content-Type` and `Content-Length` the signature covers, which the store refuses a request without |
| `key` | The key the server chose, `uploads/{sellerId}/{guid}.{ext}` with the extension taken from the allowed type |
| `expiresAt` | When `uploadUrl` stops working |

**Publishing attaches the image; the request does not send a URL.**
`PublishProduct` carries the `key` the upload returned. The service that owns
products checks the key against the caller's own `uploads/{sellerId}/` prefix
and copies the object to `products/{sellerId}/{guid}.{ext}` with
`Cache-Control: public, max-age=31536000, immutable`, as §10.8 requires, and
stores the public URL it builds from the configured base and the destination
key. A URL from the client is not accepted: the request's `ThumbnailUrl` is
replaced by the `key`, and a product published without one has no image, as a
null `ThumbnailUrl` already means. [ADR-085](adr/ADR-085-a-published-products-name-is-visible-text-and-its-thumbnail-is-https-from-a-host-the-seller-chooses.md)'s `https`
rule becomes a rule about the configured base, which is an absolute `https` URL
(`http` for a loopback host alone, which Compose's local edge is) short enough
that the base and the longest destination key (87 characters) fit a stored
image URL's 400, `ThumbnailUrl`'s and a gallery image's `Url`'s, both checked
when the host starts.

**Setting a gallery attaches each new image the same way.**
`PUT /v1/catalog/products/{id}/gallery` carries the whole gallery as keys in
order: an upload's `key`, which is checked and copied as above, or the key under
`products/` of an image the gallery already holds, which the seller's own read
returns and which keeps that image without a copy
([ADR-300](adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)).

**A key that cannot be attached is a 422, and each refusal has its own code.**
`product.image_key_invalid` is a key that is not the shape the BFF mints, is
under another seller's prefix, or arrived with no principal;
`product.image_not_uploaded` is a key with no object behind it, because the
upload was never made or has expired; `product.image_not_an_image` is an object
whose first bytes, or whose stored type, disagree with the type its key
carries, or that was replaced between the read and the copy, or whose
version the store did not report. None of them stores a product. A key longer
than the longest destination key is a 400 before any of that, from the
validator.

**The expiry rule is on `uploads/`.** Its lifecycle rule deletes objects after
one day, and `products/` has none. A copy whose publish or gallery set then
fails, in its transaction or at a later upload's attach, leaves an object
nothing names, which the retry reuses
([ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md),
[ADR-300](adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)).

**The two credential pairs are the BFF's, which writes under `uploads/`, and the
product service's, which reads `uploads/` and writes `products/`.** Compose's
local store, its credentials and the chart's store values follow
[§14.1](14-local-development.md), [§15.4](15-cicd-deployment.md) and
`docs/secrets.md`'s exception table, and this section owns only the permissions
above. The local store holds each pair to the policy
[§10.8](10-api-gateway.md#108-a-client-supplied-file) states, so a delete is
refused there as a list is, and `ProductImageStoreTests` proves both.

**The image is served from `products/` alone**, and
`ProductImageStoreTests` reads `X-Content-Type-Options: nosniff` off the local
edge, the one Compose puts in front of the store.

### E.6.12 The saved delivery address

[ADR-107](adr/ADR-107-the-bff-keeps-a-customers-saved-delivery-address-and-an-erasure-deletes-it-473.md)
decides that `Web.Bff` keeps a customer's delivery address as a prefill for
the checkout, and
[ADR-272](adr/ADR-272-a-customer-keeps-several-saved-addresses-each-with-its-delivery-details-2504-amending-adr-107.md)
that a customer keeps several. What follows is the wire contract, which the one
consumer builds against.

| | Path |
|---|---|
| Client calls | `GET /bff/v1/saved-addresses`; `PUT` and `DELETE /bff/v1/saved-addresses/{id}` |
| Service receives | `/v1/saved-addresses` and `/v1/saved-addresses/{id}` |
| Client calls, for one address | `GET`, `PUT` and `DELETE /bff/v1/saved-address` |
| Service receives | `/v1/saved-address` |
| Gateway matches, for both | `/bff/v1/{**catch-all}` |

It needs no gateway change
([§10.7](10-api-gateway.md#107-a-projection-read-and-its-event-stream)). The
subject is the principal's, the client mints `id`, a GUID, and a repeated `PUT`
or `DELETE` leaves the state the first left, all by
[§10.9](10-api-gateway.md#109-a-per-subject-resource).

**The book.** `GET` answers 200 with `addresses`, the latest saved first and
empty where there are none, each an `id` and an `address`. `PUT` answers 200
with that pair as stored, or 422 with the code `address.book_full` when `id` is
new and the customer already keeps `AddressLimits.MaxPerCustomer`; `DELETE`
answers 204.

**The single address** is the book's entry under the empty GUID, for a client
that keeps one. `PUT` answers 200 with the address as stored, or the book's 422;
`GET` answers 200 with it, or 404 with the code `address.not_found`, whatever
else the book holds; `DELETE` answers 204.

**The address opens with the order request's own fields**, so a client
prefills the checkout by copying them across: `line1`, `line2`, `city`,
`postalCode` and `country`. The delivery details follow, all optional:
`apartment`, `entrance`, `floor`, `entryCode`, `courierComment`, `leaveAtDoor`,
false where it is not sent, and `latitude` and `longitude` in degrees. A `PUT`
replaces the whole address, so a detail it leaves out is cleared. The order
request's `shippingAddress` takes the same details under the same rules, and
the order stores them
([ADR-286](adr/ADR-286-an-orders-address-carries-the-delivery-details-and-an-erasure-clears-them-2504-amending-adr-272.md)).

**The order's own fields are validated by the rule an order applies and by no
more.** A `line1`, a `city` and a `postalCode` are present, a `country` is two
ASCII letters (ISO 3166-1 alpha-2, in either case, stored in upper case), each
part fits the width the order's own validator admits and is visible text, as
`VisibleText.Holds` reads it
([ADR-213](adr/ADR-213-an-address-part-holds-no-control-format-or-separator-character-2166-amending-adr-107.md),
[ADR-386](adr/ADR-386-visible-text-holds-no-unassigned-code-point-and-a-name-the-search-cannot-spell-is-skipped-3008.md)),
so an address that saves is one an order accepts. A postcode's format is never
checked, because no format is every country's. A `line2` that is blank is stored
as none, and every part is trimmed, as an order stores an address.

**A detail is held to the same text rule and to `AddressLimits`' widths**, so a
`courierComment` is one line. A latitude and a longitude are sent together or
not at all, each inside its range, and are rounded to
`AddressLimits.CoordinateScale` decimal places.

**It is a prefill and an input to nothing**: placing an order still carries the
address in the order request, and no service reads the saved one.

**Erasure is the BFF's handler for `PersonalDataDeleteRequested`**, which
deletes each of the subject's rows in the transaction that deletes their orders
and counts it in the request's audit row, unless the row was saved under that
request
([ADR-135](adr/ADR-135-a-saved-address-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-saved-1172-amending-adr-107.md)),
and does nothing for a copy of a request whose audit row it already holds
closed
([ADR-139](adr/ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md));
the responder set does not change, since
the BFF was already one of the holders an erasure request waits on
([ADR-092](adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)).

### E.6.13 The device registration

[ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
decides that an app registers its installation's push token through
`Web.Bff`, and that the service that sends to the token owns the row — in the
reference domain Notifications, whose API host the BFF calls
([E.5.4](appendix-e-reference-domain.md#e54-the-synchronous-hops)). What
follows is the wire contract, which the app builds against.

| | Path |
|---|---|
| Client calls | `PUT` and `DELETE /bff/v1/devices/{installationId}`, and `DELETE /bff/v1/devices` |
| Gateway matches | `/bff/v1/{**catch-all}` |
| Service receives | `/v1/devices/{installationId}`, and `/v1/devices` |

It needs no gateway change. The installation id is the UUID the app minted
once per install; a path segment that is not one matches no route and answers
404. The subject is the caller's, as [§10.10](10-api-gateway.md#1010-a-write-forwarded-to-the-owning-service)
states.

**A `PUT` registers**, on every start of the app and on every rotation, with
a body of `platform` (`fcm` or `apns`), `appId`, `token`, `sequence` and
`key`, the 32 random bytes the app minted with its installation id, as
unpadded base64url
([ADR-225](adr/ADR-225-a-device-registration-moves-its-row-only-under-the-installations-key-2166-item-6.md)). **A
`DELETE` signs out**, with the sequence as its one query parameter,
`?sequence=`, and no body. The sequence is the installation's counter, raised
by the app before every request. Either answers 204 when the owning service
applies it or when it repeats the write before it, and a sign-out answers
204 whether or not there was a row to clear, and whatever its sequence when
the row is another subject's
([ADR-121](adr/ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md)).
One out of order answers 409 with the `code` `device.stale_sequence` and a
`sequence` member holding the row's. A registration whose key is not the
row's answers 409 with the `code` `device.installation_claimed` and no
`sequence`, before its sequence is read, and the app mints a new installation
id and key. A registration of an installation the service has not seen, past
the subject's `DeviceTokenOptions.MaxNewInstallations` in a window, answers 429
with the `code` `device.too_many_installations`, no `sequence` and no
`Retry-After`, and the app registers again at its next start
([ADR-426](adr/ADR-426-a-customer-adds-a-bounded-number-of-new-installations-a-day-3014-amending-adr-117.md)).

**A `DELETE` that names no installation signs every device of the caller's
out.** It takes no sequence and no body, and answers 204 whether or not there
was a row to clear
([ADR-427](adr/ADR-427-a-customer-signs-every-device-out-at-once-and-a-registration-outlives-its-session-until-they-do-3014-amending-adr-117.md)).
All three routes are `Convergent`.

**The BFF refuses a malformed request before the hop**, with 400: a platform
outside the pair,
an app id that `PushOptions.Apps` does not name for that platform, a token
that is empty, longer than `DeviceRules.MaxTokenLength`, outside printable
ASCII or a dot segment
([ADR-212](adr/ADR-212-a-value-spliced-into-an-outbound-path-segment-is-never-a-dot-segment-2165-amending-adr-084-and-adr-117.md)),
a sequence of zero or below, and a key that is not
`DeviceRules.KeyTextLength` characters of the URL-safe alphabet decoding to
32 bytes. A sequence that does not bind as an integer, or a `DELETE` of
one installation with none, is §10.5's unreadable-request 400 instead.
`PushOptions` is bound from the `Push` section, and an empty list is a
deployment that sends no push and refuses every registration.

**The hop is `NotificationsHop`, with `CallerTokenHandler`** copying the inbound
`Authorization` header, as §10.10 states. A reply `devices.proto` forbids — an
outcome left unset, an applied or repeated write carrying a sequence other than
the request's, a stale one carrying none, or a refused or limited one carrying
any — is a 500.

**The cluster half is ADR-118's.** The hop resolves `notifications-api:8081`
under Compose and in Kubernetes alike: there it is the Service of the API
host's own chart, `deploy/helm/notifications-api/`, which admits `web-bff` on
`grpc`, and `web-bff`'s policy reaches it there, the edge ADR-118 adds to
[ADR-065](adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)'s
table.

**Retention and erasure are ADR-117's**: a row not seen for
`DeviceTokenOptions.StaleAfter` is deleted, and an erasure clears the
subject's rows, bar one registered under the request
([ADR-138](adr/ADR-138-notifications-erasure-keeps-what-was-written-under-its-request-1192-amending-adr-117-and-adr-120.md)).
The count of new installations is deleted once its window has run.
The token and the key are never a log attribute, a span attribute or part
of an exception's message ([§13.4](13-observability.md)).

### E.6.14 The notification preferences

[ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)
decides that which messages a subject may be sent, on which channel, is a
journal of the subject's own acts, kept by the service that sends them, and
that the journal is the consent record. The client reads and writes it
through `Web.Bff`, which calls that service's API host as §10.10's
registration does: in the reference domain Notifications.Api
([E.5.4](appendix-e-reference-domain.md#e54-the-synchronous-hops)). What
follows is the wire contract.

| | Path |
|---|---|
| Client calls | `GET /bff/v1/notification-preferences` and `PUT /bff/v1/notification-preferences/{topic}/{channel}` |
| Gateway matches | `/bff/v1/{**catch-all}` |
| Service receives | `/v1/notification-preferences` and `/v1/notification-preferences/{topic}/{channel}` |

It needs no gateway change. A topic goes by its template key. The order
events come first — `order-placed`, `order-confirmed`,
`order-amendment-proposed`, `order-price-proposed`, `order-price-lowered`,
`order-packed`, `order-cancelled`, `payment-declined`, `payment-refunded`,
`shipment-dispatched`, `shipment-delivered` and `receipt-issued`, `order-amendment-proposed` an
amendment waiting for the customer's answer
([ADR-336](adr/ADR-336-a-customer-is-told-that-an-amendment-waits-for-their-answer-by-a-notice-no-preference-switches-off-2738.md)),
`order-price-proposed` a new price of an unpaid order waiting for the same,
`order-price-lowered` a lower one already applied
([ADR-419](adr/ADR-419-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md))
and `order-packed` an amended order's final total
([ADR-327](adr/ADR-327-an-amended-orders-final-total-is-an-eighth-notice-sent-on-orderpacked-above-revision-zero-2488.md))
— and `running-out` last, a reminder about something the subject buys regularly
([ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)).
A channel is `email`, `push` or `sms`. The owning
service's `ConsentVocabulary` holds the list, and `PreferenceRules` is the BFF's
check against it. The subject is the caller's, as on
[§10.10](10-api-gateway.md#1010-a-write-forwarded-to-the-owning-service)'s
routes.

**A `GET` reads every pair**, topic by topic in that order and each topic's
three channels, as `{ "preferences": [ … ] }`. A pair carries `topic`,
`channel`, `optedIn` and `source`: `required` for a pair the deployment is
obliged to send and for each of `order-amendment-proposed`'s,
`order-price-proposed`'s and `order-price-lowered`'s, `default` for one with
no entry, and `set` for one the subject set. A `default` pair is opted in
where its topic is an order event and out where it is `running-out`, which
nobody is sent unasked. A set pair alone
carries `setAt` and `version`, the id of its newest entry; any other carries
both as `null`. A required pair is always opted in, and the read says so
rather than offering a switch that would do nothing.

**A `PUT` sets one pair**, with a body of `{ "optedIn": <bool> }` and one
precondition: `If-Match` carrying the pair's `version` as a strong entity tag,
`"<version>"`, or `If-None-Match: *` for a pair the read showed with none. It
answers 200 with the pair as it now stands, in the read's shape, and an `ETag`
carrying its new version. A write that lost a race, because another device's
write landed since this one's read, answers 412 with the `code`
`preference.precondition_failed` and a `preference` member holding the pair as
it now stands, so an opt-in made on one device never undoes a withdrawal made
on another
([§10.11](10-api-gateway.md#1011-a-versioned-write-under-a-precondition)). A
pair the read shows as `required` answers 422 with the `code`
`preference.required`.

**The BFF refuses a malformed request before the hop**, with 400: a topic or
channel outside the vocabulary, and a body without `optedIn`, beside the
precondition shapes §10.11 lists. `PreconditionFilter` reads the two headers.

**The hop is `NotificationsHop`**, which registers the preferences client on
the same numbers as the devices client with its own breaker, and
`CallerTokenHandler` copies the inbound `Authorization` header unchanged. A
reply `preferences.proto` forbids — an outcome or a source left unset, a set
pair without its version and time, another pair with either, a pair outside the
vocabulary, or a write applied to a pair or value other than the one asked — is
a 500.

**Retention and erasure are ADR-120's**: an entry no longer current is kept for
`NotificationsJurisdictionOptions.ConsentRetention` and for as long as a kept
send names it or the entry it ended, and an erasure anonymises the subject's
entries and keeps them, bar one written under the request (ADR-138).

### E.6.15 The staff order list

[ADR-274](adr/ADR-274-staff-list-orders-behind-a-permission-of-their-own-and-a-buyer-shows-only-under-a-second-2507.md)
decides that staff list orders, and when an order on the list shows its buyer.
What follows is the wire contract.

| | Path |
|---|---|
| Client calls | `GET /api/v1/orders` |
| Gateway matches | `/api/v1/orders/{**catch-all}` |
| Service receives | `/v1/orders` |

It needs no gateway change: the route asks for a signed-in caller, and the
endpoint for `orders:list`. The buyer's own list is another route on another
host ([E.6.10](#e610-the-buyers-order-read)), and the two can differ as any two
projections can.

| Parameter | Keeps |
|---|---|
| `status` | Orders in that status, one of `OrderStatus`' names as spelt there |
| `placedFrom` | Orders placed at that instant or later |
| `placedBefore` | Orders placed before that instant, so an age is the caller's subtraction |
| `review` | `true` for orders with a review outstanding, `false` for those with none |
| `orderId` | The one order, its id whole |
| `cursor`, `limit` | [§6.5](06-cqrs.md)'s page, `limit` clamped to `GetOrdersHandler.MaxLimit` |

Filters combine, and one left out keeps everything. An unknown status is
[§10.5](10-api-gateway.md)'s validation 400, and a value that does not bind is
its unreadable-request 400. A search that finds nothing is 200 with an empty
page.

**Each item carries** `orderId`, `status`, `total`, `currency`, `lineCount`,
`placedAt`, `updatedAt`, `cancelReason`, which is `null` unless the order was
cancelled, `reviewReasons` and `buyer`. `lineCount` is the lines the order was
placed with, whatever an amendment added. `updatedAt` is when the newest event
the summary has applied happened, which says how far the row has got
([§6.6](06-cqrs.md)). The reasons are the codes outstanding in
`ordering.OrderReviews`, the earliest raised first, and empty for an order
nobody has to look at ([§9.6](09-messaging.md)).

**`buyer` is `customerId` and `shippingAddress`, and is `null` without
`orders:personal-data`.** The address is the order request's, its delivery
details included
([ADR-286](adr/ADR-286-an-orders-address-carries-the-delivery-details-and-an-erasure-clears-them-2504-amending-adr-272.md)).
It is `null` with it as well for an order an erasure has anonymised
([E.6.9](#e69-personal-data-erasure)), and a client tells the two apart by the
permission it holds.

### E.6.16 The packing workspace

[ADR-330](adr/ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)
decides that staff pack an order under a claim, how long a claim lasts and what
it guards, and
[ADR-333](adr/ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md)
what the product search finds, and
[ADR-334](adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md)
when a product found may go on the order, and
[ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)
when the customer has to agree first, and
[ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)
when they have to pay first as well, and
[ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)
which location a product put on the order is taken from, and
[ADR-381](adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)
how a line moves to another, and
[ADR-359](adr/ADR-359-a-packer-says-which-batches-a-line-came-from-under-the-claim-and-only-the-packed-event-carries-them-2523.md)
what a packer says of the batches, and
[ADR-360](adr/ADR-360-the-packers-product-search-matches-a-barcode-whole-from-the-set-ordering-keeps-of-each-product-2523.md)
that the search takes a barcode. What follows is the wire contract.

| | Path |
|---|---|
| Client calls | `/api/v1/packing/orders`, `/api/v1/packing/products` |
| Gateway matches | `/api/v1/packing/{**catch-all}` |
| Service receives | `/v1/packing/orders`, `/v1/packing/products` |

The gateway's route and every endpoint ask for `orders:fulfil`.

**The claim binds these routes and no other sender.** A picking service sends
`AmendOrder`, `MarkOrderPacked` and `CancelUnfilledOrder` to
`ordering-picking-commands`
([E.5.2](#e52-the-queues-and-broker-identities)) and claims nothing first: it
has no subject to hold a claim with, and its command passes over one a packer
holds. ADR-330 decides that, and that an adopter running both divides the
orders between them. The sender may be a service outside the platform, whose
account is granted that queue and no other of Ordering's
([ADR-338](adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md);
the steps are in
[`deploy/compose/rabbitmq/README.md`](../../deploy/compose/rabbitmq/README.md)).

| Request | Does |
|---|---|
| `GET /orders?cursor=&limit=` | The queue, oldest first: [§6.5](06-cqrs.md)'s page, `limit` clamped to `GetPackingQueueHandler.MaxLimit` |
| `GET /orders/{id}` | One order to pack |
| `POST /orders/{id}/claim` | Takes the claim, or renews the caller's own |
| `DELETE /orders/{id}/claim` | Releases the caller's claim; nothing to release is a success |
| `POST /orders/{id}/amendments` | Moves the lines it names to the quantities packed, or to another location, and puts in the products it adds, or puts both to the customer where they have to agree, and renews the claim |
| `PUT /orders/{id}/lines/{lineId}/batches` | States every batch the line was taken from, in place of what was stated before, and renews the claim |
| `DELETE /orders/{id}/proposals/{proposalId}` | Takes back what the customer has not answered, or not paid for, yet |
| `POST /orders/{id}/packed` | Marks the order packed, which ends the claim |
| `GET /products?query=&cursor=&limit=` | The products an order could be placed for now whose name holds every word of `query`, or one of whose barcodes `query` is, by name: §6.5's page, `limit` clamped to `FindPackingProductsHandler.MaxLimit` |

**The queue and the order hold a `Confirmed` order and no other.** A queue item
carries `orderId`, `placedAt`, `lineCount`, `claimedBy`, `claimLapsesAt` and
`proposalOpen`, whether the order waits for its customer's answer or payment.
The order carries `orderId`, `placedAt`, `currency`, `heldAmount`, which no
amended total passes unless the customer pays the difference first, `total`,
`revision`, `claimedBy`, `claimLapsesAt`, `substitution`, `proposal` and
`lines`, each `lineId`, `productId`, `productName`, `unit`, `quantityStep`,
`orderedQuantity`, `quantity`, `upperBound`, `replacesLineId`, `locationId` and
`batches`, each a `code` and a `quantity`, in the order of their codes and empty
where the packer has said none. `claimedBy` is `caller`, `another` or `null`,
`substitution` is `allow`, `ask` or `refuse`, `productName` is the name the
product has now, or `null` where none has reached Ordering, `quantityStep` is
`null` for a product none was published for, `replacesLineId` is the line this
one was packed in place of, or `null`, and `locationId` is where the line is
taken from, or `null` on an order confirmed before its lines knew. An order that
is unknown, not confirmed yet or already packed is a 404. None of them carries
the customer, an address or a contact.

**`proposal` is the last amendment put to the customer, or `null`**: its
`proposalId`, the amendment's own id, `state`, `total`, `proposedAt`,
`expiresAt`, `closedAt`, `null` until it ends, `supplementAmount` and
`paymentExpiresAt`, what its acceptance asked the customer to pay and until
when, both `null` where it asked for nothing, and `lines`, those it would
change and no other, each `lineId`, `productId`, `productName`, `unit`, the
`quantity` it would hold and `replacesLineId`. `state` is `open`,
`awaiting_payment`, `accepted`, `declined`, `expired`, `unpaid`, `withdrawn` or
`cancelled`; the last is never seen here, since the read holds no cancelled
order. The order's `lines` and `total` are as they stand, and change when it is
`accepted`.

**A product found is one `PlaceOrder` would price.** It carries `productId`,
`name`, `unit`, `quantityStep` and `prices`, one `amount` and `currency` for
each currency it can be ordered in. The words are matched anywhere in the name
and in any order, a barcode is matched whole and as it is written, a blank
`query` finds every such product, and one longer than
`FindPackingProductsValidator.MaxQueryLength` is §10.5's validation 400.

**An amendment is `amendmentId`, `lines`, each `lineId`, `quantity` and an
optional `locationId`, and an optional `added`, each `productId`, `quantity` and
an optional `replacesLineId` and `locationId`.** The client mints the id once
for each amendment and repeats it on a retry, which then changes nothing
([ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)).
A line it does not name keeps its quantity, and one that only adds sends
`lines` empty. An added product with a `replacesLineId` takes that line to
zero, so `lines` does not name it too, and is taken from its location. One
without names its `locationId` where the order's lines have more than one, and
the order refuses any they do not have. A line with a `locationId` is filled
from there from now on, any location Inventory has, and the customer is not
asked; where Inventory holds it and cannot move it there the order read soon
shows the line back at its old one, at a `revision` of its own. No price
travels: the order holds its lines', and Ordering prices what is added.

**The customer has to agree to an amendment that adds a product where
`substitution` is `ask`, or that takes a line above both its `upperBound` and
its `quantity`.** It is a 204 as any other is, and the order read then shows it
as an open `proposal`. One whose total is above `heldAmount` is put to them too
where the deployment asks for supplementary payments, and is
`order.amendment_refused` where it does not. Until the proposal ends, its
payment included, the order takes no other amendment and cannot be packed.

**The batches of a line are `batches`, each a `code` as it was scanned and a
`quantity` in the line's unit.** The list is the whole of what is said, so an
empty one takes it back. Together they are at most the line's `quantity`, and
an amendment that leaves the line less than that drops them, as does the line's
move to another location or back.

A write that succeeds is a 204. An amendment with no `amendmentId`, no `lines`,
more `lines` or more `added` than `OrderLimits.MaxLines`, a `null` line or
product, either with no `quantity`, or a line with an empty `locationId` is
[§10.5](10-api-gateway.md)'s validation 400, and so are `batches` left out, more
of them than `SetLineBatchesValidator.MaxBatches`, a `null` one, or one with no
`quantity` or with a `code` that is blank or longer than
`LineBatch.MaxCodeLength`. One the order refuses is §10.5's
problem, with one of these codes:

| `code` | Status | When |
|---|---|---|
| `order.not_found` | 404 | No such order |
| `order.not_claimable` | 422 | Claiming an order that is not `Confirmed` |
| `order.line_not_found` | 404 | Stating the batches of a line the order does not have |
| `order.not_claimed` | 422 | Amending or packing an order nobody holds, stating a line's batches, or withdrawing its proposal, a lapsed claim included |
| `order.claimed_by_another` | 422 | Claiming, releasing, amending or packing an order another packer holds, stating a line's batches, or withdrawing its proposal |
| `order.not_amendable` | 422 | Amending an order that is not `Confirmed` |
| `order.not_packable` | 422 | Packing an order not confirmed yet, or cancelled, or stating batches on one that is not `Confirmed` |
| `order.proposal_open` | 422 | Amending or packing an order whose customer has not answered, or not paid yet |
| `order.proposal_not_found` | 404 | Withdrawing a proposal the order never had |
| `order.proposal_closed` | 422 | Withdrawing one that has ended another way |
| `order.amendment_refused` | 422 | A rule of the order broken, which the detail states; adding a product where `substitution` is `refuse` is one |
| `order.total_beyond_ceiling` | 422 | Putting to the customer a total beyond what the order can record |
| `order.batches_refused` | 422 | A batch named twice, a quantity of zero or less or finer than the unit allows, or more than the line holds |
| `order.products_unavailable` | 422 | Adding a product with no available price in the order's currency |
| `order.quantity_off_step` | 422 | Adding a quantity that is not a multiple of the product's step |
| `order.quantity_below_minor_unit` | 422 | Adding a quantity too small to cost anything |

The last three carry `products`, as a placement's do
([E.4.3](#e43-placeorder-and-where-its-prices-come-from)).

Two claims, or an amendment and a cancellation, made at once are settled by the
order's row version, and a withdrawal and the customer's answer by the
proposal's state; the later is §10.5's 409.

### E.6.17 The cart

[ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)
decides that Ordering keeps a signed-in customer's cart, what its version means
and what an order does with it. What follows is the wire contract.

| | Path |
|---|---|
| Client calls | `/api/v1/cart` |
| Gateway matches | `/api/v1/cart/{**catch-all}` |
| Service receives | `/v1/cart` |

The gateway asks for a signed-in caller, and every endpoint, the read included,
for `orders:write`. The cart is the principal's, and no request names another's.

| Request | Does |
|---|---|
| `GET /` | Answers the cart as it stands |
| `PUT /lines/{productId}` | Puts the product at `quantity`, whatever it was at, and the cart in `currency` |
| `DELETE /lines/{productId}` | Takes the product out |
| `PUT /terms` | Replaces `currency`, `codes` and `destination` whole; codes or a destination left out are cleared |
| `DELETE /` | Empties the cart |
| `POST /merge` | Folds in the cart the caller filled before they signed in ([E.6.18](#e618-the-visitors-cart)) |
| `POST /running-out` | Adds what the caller is running out of ([E.6.20](#e620-what-a-customer-buys-regularly)) |

The paths by which a cart is shared, copied and returned are
[E.6.21](#e621-the-shared-cart)'s.

**Each of these answers 200 with the whole cart**, a customer who has none
included; the merge and the fill answer it beside what was left out.
Each change sets what it names, so one whose reply was lost is sent again, and a
repeat moves no version. The answer holds:

| Field | Holds |
|---|---|
| `version` | What `PlaceOrder` takes back as `cartVersion`; zero for a customer who has no cart |
| `currency` | What the prices are in, or `null` for a customer who has no cart |
| `lines` | In the order they were added, each `productId`, `quantity`, `availability`, `productName`, `unit`, `quantityStep` and `unitPrice` |
| `codes`, `destination` | As they were set; `destination` is `postalCode`, `city` and `country`, or `null` |
| `isCopy` | `true` while the cart is a copy of a shared one, which may be returned ([E.6.21](#e621-the-shared-cart)) |
| `quote` | What the available lines would come to as an order, in the shape `POST /v1/orders/quote` answers with, or `null` where no line is available |
| `problem` | `null`, or the `code` and `detail` of what kept the available lines from being priced as an order, with `refusedCode` and `reason`, each `null` where [E.4.3](#e43-placeorder-and-where-its-prices-come-from) gives the refusal none |

`availability` is one of four codes, and `quote` counts only the first:

| `availability` | Means |
|---|---|
| `available` | An order would take the line. It says nothing of stock, which Inventory answers once the order is placed |
| `unavailable` | No price in the cart's currency, withdrawn, or suspended; the line's last four fields are `null` |
| `quantity_off_step` | Not a multiple of the product's step |
| `quantity_below_minor_unit` | Too small a quantity to cost anything |

**Where `problem` is set, `quote` is the goods alone**, with no charge and no
discount, so a client that shows it says that delivery is still to be added.
`order.total_beyond_ceiling` is the exception, whose `quote` is `null`: what the
customer would pay is more than an order may come to. The codes are the order's
own: `order.code_unknown`, `order.code_refused`,
`order.delivery_unpriced`, `order.destination_needed`, where a pricing service
needs a destination the cart has not got, `order.pricing_unavailable` and
`order.total_beyond_ceiling`.

A change outside an order's own bounds is [§10.5](10-api-gateway.md)'s
validation 400. A product past `OrderLimits.MaxLines` is a 422 with the code
`cart.full`. A change that waits too long for the customer's lock is
[E.6.2](#e62-error-catalogue-and-refusals)'s 503.

**An order is placed from a cart by sending `cartVersion` with the cart's own
items.** The order request is otherwise unchanged and says everything itself,
so the codes, the address and the currency are the request's and not the
cart's. Placed, it leaves the cart empty. Where the cart has moved, or the items
are not its own, the answer is a 422 with the code `order.cart_changed`, whose
`detail` gives the version the cart is at and each product added, removed or at
another quantity. The client reads the cart again, shows it, and asks once more.

**A cart is deleted** once nobody has changed it for
`Ordering:Cart:AbandonedAfter`, and by the customer's erasure
([E.6.9](#e69-personal-data-erasure)).

### E.6.18 The visitor's cart

[ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)
decides that a caller who has not signed in has a cart too, how it is named and
what becomes of it at sign-in. What follows is the wire contract. Where it says
nothing, [E.6.17](#e617-the-cart) holds: the view, its fields, the bounds of a
change and the codes are the same.

| | Path |
|---|---|
| Client calls | `/api/v1/visitor-cart` |
| Gateway matches | `/api/v1/visitor-cart/{**catch-all}`, the bare path for `POST`, and `/terms` for `PUT` |
| Service receives | `/v1/visitor-cart` |

| Request | Does |
|---|---|
| `POST /` | Opens a cart with its first product, `productId`, `quantity` and `currency`, and answers `token` and `cart` |
| `GET /` | Answers the cart as it stands |
| `PUT /lines/{productId}` | As E.6.17's |
| `DELETE /lines/{productId}` | As E.6.17's |
| `PUT /terms` | As E.6.17's |
| `DELETE /` | Empties the cart, whose token still names it |

**The token is answered once, and the client sends it on every other request**
in the header `X-Visitor-Cart`. It opens the cart to whoever holds it, so a
client keeps it as it would a session. No path, log or table of the platform
holds it.

**A token that names no cart is answered as no token is.** A `GET` or a
`DELETE` answers 200 with an empty cart, at version zero. A `PUT` answers a 404
with the code `cart.not_found`, and the client opens another cart. One reason
is that the cart was merged; another is that nobody had changed it for
`Ordering:Cart:VisitorAbandonedAfter`.

**A `POST` whose answer was lost is sent again** and opens a second cart. The
first has no token anybody holds, and its window deletes it. Past
`GatewayRateLimitOptions.VisitorCartPermitLimit` openings in a window, an
address is answered [§10.3](10-api-gateway.md)'s 429.

**So is a `PUT /terms`** past
`GatewayRateLimitOptions.VisitorCartTermsPermitLimit` in a window, because each
may try discount codes
([ADR-429](adr/ADR-429-what-nobodys-customer-asks-of-the-pricing-service-is-bounded-apart-3014.md)).
The cart's lines still change.

**An order is placed by a customer**, so no order names a visitor's version.
At sign-in the client calls `POST /api/v1/cart/merge`, with no body, the
customer's own credential and the visitor's token in the header. It answers 200
with:

| Field | Holds |
|---|---|
| `cart` | The customer's cart as E.6.17 answers it, with the visitor's folded in |
| `productsLeftOut` | The ids of the visitor's products the cart had no room for |
| `codesLeftOut` | The visitor's codes past the number an order may carry |

The client then forgets the token. A merge sent again, or with a token that
names no cart, answers the customer's cart unchanged with nothing left out.

### E.6.19 The assistant's cart proposal

[ADR-351](adr/ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)
decides that the assistant proposes products and never changes a cart. What
follows is what a client reads and what it sends.

The proposal is the result of the assistant's `propose_cart` tool. It reaches
the client in the conversation it was made in, as the `result` of that call's
`tool_finished` event, and again as the `result` of the call's item in
`GET /bff/v1/assistant/conversations/{id}`, for a client that reloaded. A call
whose `ok` is false carries none, and no other tool of this host has one.

| Field | Holds |
|---|---|
| `currency` | What every amount is in |
| `lines` | One for each product, in the order proposed: `productId`, `name`, `amount`, `quantity`, `lineTotal`, `unit` and `quantityStep`, as the checkout quote's lines have them |
| `total` | The sum of the lines, as the quote's is: no charge and no discount |

**A customer accepts by what their client then sends**, and nothing is sent to
the assistant. For each line the customer keeps, the client sends
[E.6.17](#e617-the-cart)'s `PUT /lines/{productId}` with the line's `quantity`
and the proposal's `currency`, under the customer's own credential. The
quantity is what the cart's line becomes, not what is added to it, so a request
whose answer was lost is sent again, and a client shows the quantity it would
replace. The currency becomes the whole cart's.

**The cart's answer is the price.** A proposal is priced when it is made and
holds nothing: no price, no stock and no place in the cart. One accepted later
is priced then, as any change of the cart is.

**The assistant does not read the cart.** A client that wants a proposal to fit
what is already there puts the cart's lines in the turn's `context`, where the
model reads them beside the customer's words.

### E.6.20 What a customer buys regularly

[ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)
decides what Ordering derives from a customer's orders and that they may switch
it off. What follows is the wire contract.

| | Path |
|---|---|
| Client calls | `/api/v1/orders/regular-purchases` |
| Gateway matches | `/api/v1/orders/{**catch-all}` |
| Service receives | `/v1/orders/regular-purchases` |

| Request | Does |
|---|---|
| `GET /` | Answers the profile |
| `PUT /settings` | Takes `recorded`. `false` deletes the profile and keeps none from then on; `true` derives it again at once |

Both ask for `orders:write`, are about the caller alone, and answer 200 with the
profile. A `recorded` left out is a validation 400, and a repeat of either value
changes nothing.

| Field | Holds |
|---|---|
| `recorded` | Whether the customer's purchases are recorded; `true` until they switch it off |
| `products` | The soonest to run out first and at most `RegularPurchaseProfiler.MaxProducts`, the latest bought, each `productId`, `productName`, `unit`, `purchaseDays`, `intervalDays`, `lastBoughtAt`, `lastQuantity`, `runsOutAt` and `supply` |

`purchaseDays` is on how many days the product was bought, and `intervalDays`
the mean from one to the next. `productName` is `null` where Ordering has not
been told it. `runsOutAt` is an estimate, and a client that shows it says so.
`supply` is one of three codes:

| `supply` | Means |
|---|---|
| `stocked` | What was bought last should still be there |
| `running_out` | From `Ordering:RegularPurchases:RunningOutAhead` before `runsOutAt`, or from half-way to it where that is later, until `intervalDays` past it |
| `lapsed` | Overdue by more than that: the customer has stopped, or buys it elsewhere |

**A customer may ask to be reminded** when something starts to run out, by
turning on `running-out` among their
[notification preferences](#e614-the-notification-preferences)
([ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)).
A push of it carries the topic and no order, and a client opens this list.

**The assistant answers from the profile** when its customer asks, with the
`list_regular_purchases` tool, which reads it as that customer
([ADR-365](adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)).

**What is running out goes into the cart on the customer's request**,
`POST /api/v1/cart/running-out` with `currency`, which becomes the whole cart's
where something is added. It answers 200 with:

| Field | Holds |
|---|---|
| `cart` | The cart as [E.6.17](#e617-the-cart) answers it |
| `productsAdded` | The ids added, each at its `lastQuantity`, moved to the nearest its step and an order's bounds allow |
| `productsLeftOut` | The ids running out that the cart has no room for, or that have no price in that currency or are withdrawn or suspended, or whose quantity is too small to cost anything |

A product the cart already holds is in neither list and keeps its quantity, so
a request whose answer was lost is sent again. With nothing to add, the cart is
answered unchanged.

### E.6.21 The shared cart

[ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)
decides that a cart is shared as a copy behind a link, and what becomes of a
copy that comes back. What follows is the wire contract. Where it says nothing,
[E.6.17](#e617-the-cart) holds.

| | Path |
|---|---|
| Client calls | `/api/v1/shared-cart`, and the paths below under `/api/v1/cart` |
| Gateway matches | `GET /api/v1/shared-cart`, and `/api/v1/cart/{**catch-all}` |
| Service receives | `/v1/shared-cart`, and `/v1/cart` |

| Request | By | Does |
|---|---|---|
| `POST /cart/share` | The sender | Makes a link to what is in the cart now, and answers `token` and `expiresAt` |
| `GET /shared-cart` | Whoever holds the link, signed in or not | Answers what was shared, priced now |
| `POST /cart/copy` | The recipient | Makes the caller's cart a copy, and answers the cart |
| `POST /cart/copy/return` | The recipient | Returns the copy as it is now, and answers `differences`, the number of products it differs in |
| `GET /cart/returned` | The sender | Answers the copies that came back, the latest first and at most `GetReturnedCartsHandler.MaxReturned` |
| `PUT /cart/returned/{returnedCartId}/differences/{productId}` | The sender | Takes `apply`: `true` sets the product in the cart as it came back, `false` leaves the cart alone. Either way the difference is settled, and the answer is the cart |

**The token goes in the header `X-Shared-Cart`**, on the read, on the copy and,
where the client means one link, on the return. A client puts it in its own
link after the `#`, which a browser sends to no server. Sharing a cart that has
not changed answers the same token and starts its time again. An empty cart is
a 422 with the code `cart.empty`.

The read answers 200 with:

| Field | Holds |
|---|---|
| `own` | `true` where the caller is signed in and shared it themselves, so there is no copy to take |
| `expiresAt` | When the link stops working |
| `currency`, `lines`, `quote`, `problem` | As E.6.17's, in the sender's currency, with no code and no destination |

A token that names nothing is a 404 with the code `shared_cart.not_found`, and
one whose time is up a 404 with `shared_cart.expired` until it has been expired
for `Ordering:SharedCart:Window`. The copy answers the same two, and so does the
return, for the link the cart is a copy of. A customer keeps at most
`ShareCartHandler.MaxLinks` links, and one that a later share displaces names
nothing from then on, whatever its `expiresAt` said.

**The copy replaces the lines of the caller's cart** and keeps its currency,
codes and destination, so its prices are the caller's own. A cart that holds
anything is refused as a 422 with the code `cart.not_empty` unless the body says
`"replace": true`, and a caller's own link as `shared_cart.own`. While the cart
is a copy its `isCopy` is `true`, and a client offers to return it. Taken again,
a copy that still holds something is left as it was edited.

**Returning leaves the copy with the recipient**, who may edit it and return it
again, which replaces what they returned before. A copy unchanged since brings
back nothing its sender has settled, for as long as the return is kept. A cart
that is no copy is a 422 with the code `cart.not_a_copy`. Where the cart is a
copy, a return whose `X-Shared-Cart` is anything but its link's token, one that
names nothing included, is a 422 with the code `cart.other_copy` and returns
nothing; one that leaves the header out returns whatever copy the cart is.

Each returned copy is `id`, `returnedAt` and `differences`, and each of those:

| Field | Holds |
|---|---|
| `productId`, `productName`, `unit` | The product; `productName` is `null` where Ordering has not been told it |
| `shared` | The quantity that was shared, or `null` for a product the recipient added |
| `returned` | The quantity that came back, or `null` for a product they took out |
| `inCart` | The quantity in the sender's cart now, or `null` for none |

The sender is told neither who read the link nor who returned a copy. An `apply`
left out is a validation 400, an id that names no copy returned to the caller a
404 with the code `returned_cart.not_found`, and a product with no room in the
cart `cart.full`, which settles nothing. A difference settled already is
answered with the cart unchanged. A copy with every difference settled is no
longer listed, and one nobody settles is deleted after
`Ordering:SharedCart:Window`.

### E.6.22 An order's receipts

[ADR-366](adr/ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)
decides who may read an order's fiscal receipts and where the customer's id
comes from. What follows is the wire contract.

| | Path |
|---|---|
| Client calls | `GET /api/v1/receipts/{orderId}` |
| Gateway matches | the same, for `GET` alone |
| Service receives | `/v1/receipts/{orderId}` |

It answers 200 with `orderId` and `receipts`, the sale's first and then each
refund's by when it fell due. The list is empty while a packed order owes none
yet.
Each receipt is:

| Field | Holds |
|---|---|
| `receiptId` | The receipt's own id |
| `kind` | `sale` or `refund` |
| `state` | `pending`, `issued`, `refused` or `abandoned` |
| `refundId` | The refund it is for, `null` on a sale's |
| `amount`, `currency` | What it states |
| `dueAt` | When it fell due |
| `issuedAt`, `fiscalReference` | When the fiscal channel says it was issued, and under what reference; `null` until it is |
| `verificationUrl`, `verificationCode` | Where the customer checks it, and what a code on a screen holds; either may be `null` on an issued one |
| `refusalReason` | Why it was refused, to a caller with `receipts:admin`; `null` to a customer |

To a customer, an order is a 404 where it is another's, where its packing has
not reached Receipts, where it was cancelled unpacked, where its customer was
erased, and where it was packed before the packing named one. To a caller with
`receipts:admin` it is a 404 only where Receipts has not heard of it. A client
offers the read once the order's detail has a `receiptIssuedAt`
([E.6.10](#e610-the-buyers-order-read)), which an order can have and still
answer 404 here, where it was packed before then. Every answer is
`Cache-Control: no-store`, because whoever holds a verification value can open
the receipt.

### E.6.23 The fridge scan

[ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)
decides that a customer may scan their fridge with a camera, and what becomes of
the photos. What follows is the wire contract. Each path is a 404 while the
scan is off.

| Client calls, under `/bff/v1/assistant/scans` | Does |
|---|---|
| `GET /` | What to show before the camera opens |
| `POST /` | Opens a scan, in place of any the customer had, with `locale`, the language products are named in |
| `POST /{id}/frames` | Reads one frame, the request's whole body, and answers with the scan so far |
| `DELETE /{id}` | Forgets the scan; 204 |

`GET /` answers `notice`, `frameType`, `maxFrameBytes` and `maxFrames`. **A
client shows `notice` before it opens the camera**, as it is written: it says
where a photo goes and how long it is kept. `POST /` answers `id`, `expiresAt`
and `regularPurchases`.

A frame is answered with:

| Field | Holds |
|---|---|
| `found` | The products found since the scan opened, past `PhotoScan.MaxFound` only the regular ones: `name`, and `productId` for one the customer buys regularly, otherwise `null` |
| `regularNotSeen` | The products they buy regularly that no frame has shown, each `productId` and `name`: the first `PhotoScan.MaxRegular` of those in the profile that have a name and have not `lapsed` |
| `regularPurchases` | `read`, `switched_off` where the customer switched the [profile](#e620-what-a-customer-buys-regularly) off, or `unavailable`, also of a platform that keeps no such profile; under the last two `regularNotSeen` is empty and says nothing |
| `partsSeen` | The parts of the fridge seen so far, of `FrameReader.Parts` |
| `hint` | What to ask of the customer next, of `FrameReader.Hints`, which the client words itself |
| `complete` | `true` when the whole fridge was seen, with the hint `done` |
| `framesLeft` | How many more frames the scan takes |

**One frame is read at a time.** The client waits for an answer and then sends
the camera's latest frame, not the ones it passed over. A frame sent meanwhile
is a 409, `assistant.frame_running`, and one past the last a 409,
`assistant.scan_spent`. A 503, `assistant.frame_unread`, is a frame the model
gave no usable answer to: the scan stands, and the client sends another. A 408
is a frame that took longer than `PhotoScanEndpoints.UploadTimeout` to arrive,
and the client sends a smaller one. A 404 is a scan that ended, and the client
opens a new one.

**The client sends a frame upright and small.** The server drops a photo's
metadata, the note that says which way up it is included.

`found` is what a model saw, so a client lets the customer correct it.
`regularNotSeen` is what no frame showed, which is not the same as run out.

## E.7 §12: the test strategy

This section holds what [§12](12-test-strategy.md) no longer states: which
suites the reference domain keeps its cases in, and the cases the chapter
compares a rule against. The chapter owns the rules and the shape of each
sample; every project, file and test below is one service's, in the reference
domain, and an adopter replaces it with their own.

### E.7.1 The journey and the outbound hops

`src/Services/` is the roster of what the journey walks. The journey of
[ADR-093](adr/ADR-093-the-journey-test-walks-one-order-across-the-services-and-asserts-that-they-converge.md)
walks one order across Catalog, Ordering, Inventory, Payments, Shipping,
Notifications and Receipts, each the real host under its own broker account.

The outbound-hop row of §12.1 has four suites in the reference domain:

| Suite | What it holds |
|---|---|
| `Web.Bff.Tests` | §9.7's pricing hop: the timeout hierarchy, the credential handler's position and the realm; and the registration hop of [ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md): its timeout hierarchy, and the caller's own token in place of a credential handler, against a stub Notifications on loopback; and the stock hop of [ADR-154](adr/ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md): its timeout hierarchy, the tool's answers and the contract, against a stub Inventory on loopback; and the regular purchases' hop of [ADR-365](adr/ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md): the same three, and the token of the customer whose turn it is, against a stub Ordering on loopback |
| `Shipping.Worker.Tests` | The first two properties, for the address read of [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md), against a stub Ordering on loopback |
| `Exchange.Api.Tests` | The first two properties, for the calls [ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md) gives its worker, against a stub handler; `Web.Bff.Tests` holds the realm |
| `Notifications.Worker.Tests` | All three, for the contact read the same record adds: the first two against a stub Keycloak on loopback, and the realm against a real one, which is also the owner the read asks |

§12.7's conformance suites are three. `tests/Payments.Conformance.Tests` is for
the neutral payment protocol `docs/protocols/` owns. It runs in the unit stage
on the payment simulator it starts in process, and its README owns what it
is given and how a connector is held to it
([ADR-259](adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)).
`tests/Shipping.Conformance.Tests` is for the neutral carrier protocol, on the
carrier simulator and the same terms
([ADR-275](adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).
`tests/Notifications.Conformance.Tests` is for the neutral SMS protocol, on
the SMS simulator and the same terms, from the release whose chart can name a
provider ([ADR-285](adr/ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)).

### E.7.2 The fixture and the suites it serves

Ordering's domain tests are in `tests/Ordering.Domain.Tests/OrderTests.cs`,
which builds its orders with its own `AnOrder` helper under other test names
than §12.2's and §12.3's samples use; `OrderBuilder` is not in the tree.

Ordering's fixture is `tests/Ordering.TestSupport/ServiceFixture.cs`, derived
from the shared body, and the host it starts is `OrderingApiFactory` beside
it. Ordering calls no peer and never binds `ServiceIdentityOptions` (§9.7), so
its factory is given no `Identity:Client`. Its test scheme is
`tests/Ordering.TestSupport/TestAuthHandler.cs`.

The suites and builders §12 cites this section for, under `tests/`; the files in
`Ordering.Application.Tests` take no fixture (E.7.3):

| Project | File | Holds |
|---|---|---|
| `Ordering.Api.Tests` | `PlaceOrderTests.cs` | The place-order handler suite, over HTTP because the handler binds a subject; prices are seeded straight into `ordering.ProductPrices` |
| `Ordering.Api.Tests` | `OutboxDispatcherTests.cs` | The dispatcher's per-row isolation and its attempt cap, beside the unhandled-row test |
| `Ordering.Application.Tests` | `SagaContracts.cs` | The contract builders of the saga suite |
| `Ordering.Application.Tests` | `OutboxSerialisationTests.cs` | The `Local` lane's payload contract (§9.4) |
| `Ordering.TestSupport` | `Outbox/OutboxRows.cs` | The builders the dispatcher tests use |

### E.7.3 Where the handler tests live

Catalog is the only service whose Application and Api suites share §12.4's
fixture: both take it, which is why `*.TestSupport` exists. The other services'
Application suites reference `Common.TestSupport` alone.

Ordering departs from it for a reason that is the code's rather than the
chapter's.
Its handler tests that need the fixture live in `Ordering.Api.Tests`, because
`ICurrentUser` is `HttpContextCurrentUser` and a handler resolved in a bare
scope has no principal to bind a subject from. So `Ordering.Application.Tests`
references no `Ordering.TestSupport`, declares no fixture collection and needs
no container: beside §12.5's saga suite it holds the handler tests that
construct a handler over fakes. Its one collection,
`OrderFulfilmentSagaCollection`, carries no fixture and keeps that suite's
buses from running side by side. Among Ordering's own suites
`Ordering.TestSupport` has one consumer rather than two. `docs/testing.md` says
the same thing from the other side.

### E.7.4 The order summary cases

The cases of §12.4's order summary section are owed by Ordering's escalated
history query, over the `ordering.ProductPrices` and `ordering.Products`
tables, and the products they resolve are Catalog's: each resolved
`SummaryProduct` carries Catalog's name and its thumbnail. The thumbnail and
that query are not built ([§6.6](06-cqrs.md)); only the prices and the names
exist.
`ProductPublished.ThumbnailUrl` is `string?`, which is the nullable shape
Catalog promises, and the late-arrival case rests on it.

All of the cases will belong in `Ordering.Api.Tests`.
`Ordering.Application.Tests` deliberately carries no `Ordering.TestSupport`
reference and says so in its csproj, so Ordering's real-schema tests are homed
one project over; `ProductPriceProjectionTests` is already there for exactly
this reason.

### E.7.5 The ownership and subject suites

The cancel endpoint's suite is
`tests/Ordering.Api.Tests/OrderOwnershipTests.cs`.

The subject rule's tests are in `PlaceOrderTests` (the attributed order) and
`OrderOwnershipTests` (the owner cancelling their own order), and the dispatcher
pair is in `SagaCommandHandlerTests`. A customer reads only their own orders
has no Ordering test, because Ordering's own history query, §6.5's as §6.6
escalates it, is not built. The buyer's history the BFF serves is under the
same rule ([§10.7](10-api-gateway.md)), and `Web.Bff.Tests`' `OrderEndpointTests`
asserts a stranger's page is empty.

The mapper tests are in
`tests/Ordering.Application.Tests/CommandMapperTests.cs`.

### E.7.6 The saga suite

The suite is the `OrderFulfilmentSaga*Tests` classes in
`tests/Ordering.Application.Tests/`, one per subject. Two start no harness to
judge the saga: `OrderFulfilmentSagaDefinitionTests` reads the machine without
running it, and `OrderFulfilmentSagaOrdersOfEventsTests` searches every order in
which its events may arrive, the machine and the decisions together. The others
share the registration in `OrderFulfilmentSagaHarness.cs`. What the saga decides
about one event is `OrderFulfilmentDecisionsTests`' beside them.

### E.7.7 The contract discovery

The domain assembly that §12.6's `No_contract_names_a_domain_type` keeps out
of a consumer is, for the order contracts, `Ordering.Domain`.

### E.7.8 The pricing hop and the address read

The pricing hop of §9.7 is the BFF's call to Catalog. The BFF's
`Web.Bff.Tests` drive its endpoint against `StubCatalog`, a hand-written gRPC
server modelling Catalog, whose drift from the real service is of four
kinds: filtering currency case-sensitively where Catalog does not, echoing
the request's spelling of the currency, formatting amounts at the test's
scale rather than the column's `decimal(19,4)`, and enforcing no request
ceiling at all.

- **The consumer's guard.** `CheckoutEndpoints` compares a reply's currency to
  the request's with `OrdinalIgnoreCase`, because Catalog answers `GBP` to a
  request for `gbp`.
- **The provider's side.** `PricingContract.cs` is linked into
  `Catalog.Api.Tests`, exactly as `pricing.proto` is linked into `Web.Bff`.
- **The amount's scale.** Catalog's column scale reaches the wire as
  `49.9900`.
- **What the contract leaves to the provider.** Catalog also refuses a
  malformed product id, a non-canonical GUID and an anonymous caller, which
  stay `PricingServiceTests`'.
- **The request ceiling.** `CheckoutEndpoints` holds no copy of Catalog's
  `MaxProductIds`. The quote bounds its own line count at
  `OrderLimits.MaxLines`, not a copy of Catalog's, so a basket past the
  ceiling fails validation before the hop and Catalog is never asked; the
  provider verification holds Catalog to the refusal either way, and the
  failure to watch for is a quote that refuses baskets Catalog would have
  priced, or accepts ones it would not.

The address read of ADR-052 is Shipping's worker asking Ordering, and
Ordering's API suite pins each of the statuses the worker tells apart against
the real provider. `Shipping.OrderingStub`'s `StubOrdering` is still a
hand-written stub.

The registration hop of
[ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
is the BFF asking Notifications.Api, and `StubNotifications` stands in for it
in `Web.Bff.Tests`. It applies every write unless told otherwise and models
none of the ordering, because the BFF computes nothing over a reply: it maps
the outcome to a status, checks the sequence against the one it sent, and
relays a stale reply's sequence. Notifications' `DeviceRegistrationTests` pins
each outcome and its sequence against the real store, and `DevicesService`
maps them onto the reply one to one.

## E.8 §13 and §14: observability and local development

This section holds what [§13](13-observability.md) and
[§14](14-local-development.md) no longer state about the reference domain's
services: the value of each `<Service>` placeholder in their samples, the
cases their rules were argued from, and the sample resources that name a
service. Where a chapter's sample writes `<Service>` or `<service>`, the
reference domain's value is Ordering, `ordering`, unless the row says
otherwise.

**The placeholders (§13.3, §13.5, §13.6, §14.1).** The chapters write a
service's name three ways: `<Service>` (also `Service` inside a namespace) is
the cased directory name under `src/Services/`, `<service>` is its lowercase
form, and `{service}` is only ever §8.3's key prefix, the host's
`ApplicationName`.

**The hosts `AddObservability` names (§13.2).** Its code comment
(`src/BuildingBlocks/Common.Web/ObservabilityExtensions.cs`) reads
"`Catalog.Api` and `Catalog.Worker` both own `Catalog.*`; a name with no dot
owns itself". In the reference domain `Catalog.Api` exports the `Catalog.Outbox`
meter, and a service's own meters are `Catalog.*` by that rule.

| Sample | What the chapter writes | The reference domain's value |
|---|---|---|
| §13.3, the business-metrics type | `src/Services/<Service>/<Service>.Application/Orders/OrderMetrics.cs`, `namespace <Service>.Application.Orders;`, `factory.Create("<Service>.Orders")` | `src/Services/Ordering/Ordering.Application/Orders/OrderMetrics.cs`, `namespace Ordering.Application.Orders;`, `factory.Create("Ordering.Orders")` |
| §13.3, the projection that records it | `<Service>.Infrastructure/Projections/` | `Ordering.Infrastructure/Projections/` |
| §13.5, the readiness registration | `Add<Service>Infrastructure` in `src/Services/<Service>/<Service>.Infrastructure/DependencyInjection.cs`, `GetConnectionString("<Service>")` | `AddOrderingInfrastructure` in `src/Services/Ordering/Ordering.Infrastructure/DependencyInjection.cs`, `GetConnectionString("Ordering")` |
| §13.6, the outbox gauges' registration and the initialiser | `new OutboxMeter("<Service>.Outbox")` in the same `DependencyInjection.cs`, `src/Services/<Service>/<Service>.Infrastructure/Observability/` | `new OutboxMeter("Ordering.Outbox")` in Ordering's `DependencyInjection.cs`, `src/Services/Ordering/Ordering.Infrastructure/Observability/`, whose initialiser names `PricingMetrics` ([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)) and `PriceCopyMetrics` ([ADR-415](adr/ADR-415-a-changed-price-records-how-late-it-reached-ordering.md)) too |
| §13.6, where `OrderMetrics` lives and its registration test | `<Service>.Application`, `tests/<Service>.Api.Tests/MetricsRegistrationTests.cs` | `Ordering.Application`, `tests/Ordering.Api.Tests/MetricsRegistrationTests.cs` |
| §14.1, a service's migrator and API unit | `<service>-migrator`, `<service>-api`, `<Service>.Migrator`, `<Service>.Api`, `<SERVICE>_CONNECTION` | `deploy/compose/services/ordering.yml`, the unit below |
| §14.1, running a host under the override | `<Service>.Api`, `ConnectionStrings__<Service>`, `<service>-svc` | `Ordering.Api`, `ConnectionStrings__Ordering`, `ordering-svc` |
| §14.1, the override's entries | `<service>-migrator`, `<service>-api` | `ordering-migrator`, `ordering-api` |
| §14.2, the AppHost sample | `serviceDb`, `serviceMigrator`, `service`, `<Service>Migrator` | `orderingDb`, `orderingMigrator`, `ordering`, `OrderingMigrator`; the Catalog resources the chapter omits are below |

**Cases §13 was argued from.**

- *Where the business metrics live (§13.3).* `OrderMetrics` records domain
  quantities, so it cannot sit in `Common.Application`. Its call sites
  are projections, which are Infrastructure, so Infrastructure would also
  compile; it belongs in `Ordering.Application` anyway, because the type
  is a statement about the business vocabulary (placed, cancelled, fulfilled).
- *The never-log vocabulary (§13.4).* `pin` is absent from `SensitiveKeys`
  because matching is by substring and `Shipping` contains it. The remark in
  `src/BuildingBlocks/Common.Web/SensitiveKeys.cs` names the service.
- *Where the redaction test lives (§13.4).* A building block asserted in
  Ordering's suite is one that moves house if Ordering ever does, so the test
  is in `Common.Web.Tests`.
- *The retention window of a log (§13.4).* Notifications'
  `Jurisdiction:LogRetention` is the window its `NotificationLog` rows are kept
  as evidence, which its own purge applies; the chapter keeps that sentence as
  its own evidence.
- *Hosts with no public API (§13.5, §13.6).* Shipping and Notifications both
  ship a migrator and register a SQL check, and neither has a public API, so
  without an initialiser `RequestMetrics` would not exist on either until its
  first dispatched command or query. The BFF's readiness set is
  its own SQL and the bus, but its SQL alone on its assistant release
  ([ADR-223](adr/ADR-223-the-assistants-release-runs-under-assistantonly-holding-no-broker-account-and-no-store-pair-2166-item-14.md)), and Catalog's hop is
  kept out of it.
- *Second hosts (§13.6).* `Payments.Worker` has `WorkerMetricsInitialiser`,
  and `Notifications.Api` has `ApiMetricsInitialiser`, whose one type is
  `RequestMetrics`, as that host has no bus. `Payments.Api` names its own
  `NotificationMetrics` in `NotForced`: the rate limiter builds
  `NotificationRatePolicy`, which takes it, as the host starts.
- *Work outside a consumer (§13.6, queue backlog).* Shipping's fulfilment and
  tracking passes keep their work in the service's own tables, so the backlog
  alert cannot see them; §15.3 names the gauge that does.
- *Replicas (§13.6, outbox gauges).* §15.3's Ordering chart runs three
  replicas, so `sum` over the table-wide gauges reports three times the
  backlog.
- *The scaffold's template (§13.6).* Catalog is what §4.5's scaffold renders,
  so it registers the outbox gauges and every rendered publisher inherits
  them.
- *A read model with no outbox row (§13.7).* Ordering's
  `ordering.ProductPrices` is fed by another service's contract and never
  touches the outbox, so `projection.lag` is empty for it; the producer of
  that signal every placed order reaches is `OrderSummaryProjection` (§6.6).
  How late a changed price reached it is `pricing.copy.lag` (§13.3).
  `ordering.Products` and `ordering.ProductBarcodes` are fed the same way and
  have no such signal.
- *Event end-to-end in the load run (§13.7).* The run's orders publish
  `OrderPlaced` and `OrderConfirmed`, which Payments, Notifications, Shipping
  and the BFF consume through `IntegrationEventConsumer<T>`, so
  `deploy/observability/slo/slo.js` asserts the row over those two messages.

**The domain alerts and their runbooks (§13.6, §13.9).** The rows stay in the
chapter, because `deploy/observability/check.py` reads each runbook name there;
this table says whose signal each reads.

| Alert (§13.6) | Service | Signal |
|---|---|---|
| Unattributed order | Ordering, read by the BFF | `bff.orders.unattributed` |
| Address read refused | Shipping, reading Ordering | `shipping.address.refused` |
| Contact read refused | Notifications | `notifications.contact.refused` |
| Erasure requests overdue | Privacy | `privacy.erasure.overdue`, with `Privacy:CompletionSlo` |
| Unscanned shipments | Shipping | `shipping.shipments.unscanned` |
| Payment pending overdue | Payments' worker | `payments.reconciliation.pending.age`, with `ReconciliationMetrics.Overdue` |
| Payment needing a person | Payments' worker | `payments.reconciliation`, by outcome |
| Payment notifications refused | Payments' API | `payments.notifications`, by outcome |
| Payment notifications missing | Payments' worker and API | `payments.reconciliation` against `payments.notifications` |
| Payment reconciliation faulting | Payments' worker | `payments.reconciliation`, by outcome |
| Payment refund overdue | Payments' worker | `payments.refunds.overdue`, with `ReconciliationOptions.RefundOverdueAge` |
| Payment collection overdue | Payments' worker | `payments.collections.overdue`, with `ReconciliationOptions.CollectionOverdueAge` |
| Payment capture failed | Payments' API | `payments.captures`, by outcome |
| Stuck process | Ordering | `business.process.overdue` for `order-fulfilment`, with `FulfilmentProcessStats.Margin` |
| Orders awaiting review | Ordering | the rows in `ordering.OrderReviews` |
| Lines taxed by default | Ordering | `orders.lines.taxed_by_default`, by reason |
| Pricing reservations given up | Ordering | `ordering.pricing.reservations.given_up`, by call |
| Changed prices late | Ordering | `pricing.copy.lag`, its samples above 120 s |
| Receipt failed | Receipts | `receipts.ended`, by outcome |
| Receipt overdue | Receipts | `receipts.overdue`, with `FiscalOptions.OverdueAge` |
| Exchange import stale | Exchange | `exchange.import.stale`, by flow, with `ImportOptions.StaleAfter` |
| Exchange sales unsent | Exchange | `exchange.export.overdue`, by what waits, with `ExchangeStats.SaleOverdueAfter` |
| Exchange document refused | Exchange | `exchange.export.refused` |
| Exchange refusals rising | Exchange | `exchange.import.refusals.open`, by flow |

The Payments rows are
[ADR-256](adr/ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)'s,
but for the refund's, which is
[ADR-260](adr/ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)'s,
the collection's, which is
[ADR-281](adr/ADR-281-a-payment-on-delivery-nobody-reports-on-is-counted-from-its-opening-and-alerted-on-2533-amending-adr-256-and-adr-271.md)'s,
and the capture's, which is
[ADR-261](adr/ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)'s.
`payments.provider.unavailable` carries no rule of its own: an outage the
API meets reaches `payments-commands_error`, `payments-events_error` for a
despatch's capture or a cancellation's void, or
`payments-amendment-events_error` for the end of a closed proposal's supplement,
which the error-queue row pages on, and one the worker alone meets is the
faulting row's, whose runbook reads the counter to tell the two apart.

`shipping.shipments.overdue` carries no rule yet, by decision: a threshold on
how long a due shipment has waited wants a baseline under load, and none
exists until §13.7's load run has a staging environment to run against, which
this repository does not have. It, `shipping.shipments.waiting` and
`shipping.carrier.unavailable` are read by `queue-backlog.md`'s procedure for a
worker whose wait is outside a consumer.

**Cases §14 was argued from.**

- *The unit with no client credentials (§14.1).* Ordering's API carries the
  authority, to validate inbound tokens, and no `Identity__Client__*`:
  Ordering calls no peer synchronously, because prices come from a local
  projection (§6.4) and the rest goes over the broker. The pricing service an
  override names takes a key of its own.
- *The mail relay (§14.1).* Mailpit runs in Notifications' own unit beside the
  worker that submits to it, which reaches it as `mailpit:1025`; both its ports
  bind loopback alone.
- *The exported key (§14.1).* `AddOrderingInfrastructure` reads
  `ConnectionStrings:Ordering` and `AddSqlServer` throws without it, so
  exporting Catalog's key for an Ordering host cannot start the process; the
  migrator takes `ConnectionStrings__OrderingMigrator`.
- *The pinned ports (§14.1).* Ordering's `appsettings.json` pins 8080 and 8081
  (ADR-052), and 8080 on the host is Keycloak's, so a host run moves Ordering
  to 5101 and 8082. `deploy/compose/README.md` gives Catalog's pair beside
  Ordering's.
- *The seeders (§14.3).* `CatalogSeeder` and `InventorySeeder` write what
  their services' own commands would have: each product with the
  `ProductPublished` outbox row `PublishProduct` stages, each count with the
  `StockLevelChanged` row `SetOnHand` stages, so Ordering's prices, the BFF's
  names and Catalog's stock levels fill through the platform's delivery.
  Inventory is seeded directly because stock reaches it through its own API and
  from no event. The gate that keeps a seeder out of production is in
  `src/Services/Catalog/Catalog.Migrator/MigratorHost.cs`.

**The Ordering unit (§14.1).** The chapter's sample is this file's shape,
`deploy/compose/services/ordering.yml`.

```yaml
ordering-migrator:
  build:
    context: ../../..
    dockerfile: src/Services/Ordering/Ordering.Migrator/Dockerfile
  read_only: true
  tmpfs: [ /tmp ]
  environment:
    ConnectionStrings__OrderingMigrator: "${ORDERING_MIGRATOR_CONNECTION:-Server=sql;Database=Ordering;User Id=sa;Password=${SQL_PASSWORD:-Local_Dev_Pa55w0rd!};TrustServerCertificate=True}"
    DOTNET_ENVIRONMENT: Development
  depends_on:
    sql: { condition: service_healthy }
  restart: "no"

ordering-api:
  build:
    context: ../../..
    dockerfile: src/Services/Ordering/Ordering.Api/Dockerfile
  read_only: true
  tmpfs: [ /tmp ]
  environment:
    ASPNETCORE_ENVIRONMENT: Development
    ConnectionStrings__Ordering: "${ORDERING_CONNECTION:-Server=sql;Database=Ordering;User Id=sa;Password=${SQL_PASSWORD:-Local_Dev_Pa55w0rd!};TrustServerCertificate=True}"
    ConnectionStrings__RabbitMq: "amqp://ordering-svc:local-dev-ordering@rabbitmq:5672"
    Identity__Authority: "http://keycloak:8080/realms/commerce"
    ConnectionStrings__RedisCache: "redis-cache:6379,user=ordering-svc,password=local-dev-ordering"
    ConnectionStrings__RedisCoordination: "redis-coordination:6379,user=ordering-svc,password=local-dev-ordering"
  ports: [ "127.0.0.1:5101:8080" ]
  healthcheck:
    test: [ "CMD", "dotnet", "Ordering.Api.dll", "--probe" ]
  depends_on:
    ordering-migrator: { condition: service_completed_successfully }
    rabbitmq: { condition: service_healthy }
    keycloak: { condition: service_healthy }
    redis-cache: { condition: service_healthy }
    redis-coordination: { condition: service_healthy }
```

**Running the Ordering host under the override (§14.1).**

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Ordering='Server=localhost;Database=Ordering;User Id=sa;Password=Local_Dev_Pa55w0rd!;TrustServerCertificate=True'
export ConnectionStrings__RabbitMq='amqp://ordering-svc:local-dev-ordering@localhost:5672'
export Identity__Authority='http://localhost:8080/realms/commerce'
export ConnectionStrings__RedisCache='localhost:6379,user=ordering-svc,password=local-dev-ordering'
export ConnectionStrings__RedisCoordination='localhost:6380,user=ordering-svc,password=local-dev-ordering'
# Not a key the host throws without, but a bind it fails: Ordering's
# appsettings.json pins 8080 and 8081 (ADR-052), and 8080 on the host is
# Keycloak's. deploy/compose/README.md gives Catalog's pair beside these.
export Kestrel__Endpoints__Rest__Url='http://localhost:5101'
export Kestrel__Endpoints__Grpc__Url='http://localhost:8082'
```

**The override's entries for Ordering (§14.1).**

```yaml
services:
  ordering-migrator:
    profiles: [ "excluded" ]
  ordering-api:
    profiles: [ "excluded" ]
```

**The AppHost's reference resources (§14.2).** The chapter's AppHost sample
writes one service, `service`; the reference domain's AppHost runs Ordering and
Catalog, with these resources in place of the sample's. The RabbitMQ comment
names the saga service:

```csharp
// (ADR-021). Ordering's saga schedules through the delayed message exchange,
// which is a community plugin no official image carries — so this line brings
// up a broker that takes UseDelayedMessageScheduler, connects, reports
// healthy, and then hangs on the first saga schedule. §14.1 builds
// deploy/compose/rabbitmq for exactly that reason.
//
// It is left as the stock call because Aspire is not adopted (ADR-011) and a
// sample nobody compiles is the wrong place to invent an image-build API.
// **Adopting Aspire means closing this first**: point the resource at the
// same Dockerfile, or run Ordering against Compose. Catalog's test fixture
// may stay on the base tag and says why — it schedules nothing — and this
// AppHost runs Ordering, so it does not have that excuse.
```

The databases, `bffDb` as the chapter has it:

```csharp
var orderingDb = sql.AddDatabase("Ordering");
var catalogDb = sql.AddDatabase("Catalog");
```

The migrators, `bffMigrator` as the chapter has it:

```csharp
var orderingMigrator = builder
    .AddProject<Projects.Ordering_Migrator>("ordering-migrator")
    .WithReference(orderingDb, connectionName: "OrderingMigrator")
    .WaitFor(sql);

var catalogMigrator = builder
    .AddProject<Projects.Catalog_Migrator>("catalog-migrator")
    .WithReference(catalogDb, connectionName: "CatalogMigrator")
    .WaitFor(sql);
```

The two services and the comments between them. The gateway references both
`ordering` and `catalog`, and the BFF references `catalog`:

```csharp
var ordering = WithPlatformIdentity(
    builder
        .AddProject<Projects.Ordering_Api>("ordering-api")
        .WithReference(orderingDb)
        .WaitFor(orderingDb)
        .WithReference(cache)          // → ConnectionStrings:RedisCache
        .WithReference(coordination)   // → ConnectionStrings:RedisCoordination
        .WithReference(mq)
        .WaitFor(mq)
        // Gate on the migrator completing, not merely starting — the Compose
        // equivalent is service_completed_successfully (§14.1).
        .WaitForCompletion(orderingMigrator)
        // Pinned ports, moved as Catalog's are below; 8082 because Catalog's
        // h2c listener holds 8081 (ADR-052).
        .WithEnvironment("Kestrel__Endpoints__Rest__Url", "http://localhost:5101")
        .WithEnvironment("Kestrel__Endpoints__Grpc__Url", "http://localhost:8082")
        .WithHttpHealthCheck("/health/ready"));   // authority only — no peer calls

// Catalog and Ordering are the resources here whose ports Aspire does NOT get
// to choose. Each appsettings.json declares Kestrel:Endpoints — 8080 for REST
// and 8081 for its gRPC surface, because a cleartext port cannot serve HTTP/1.1
// and h2c at once — and declaring that section suppresses ASPNETCORE_URLS and
// ASPNETCORE_HTTP_PORTS entirely, which is how Aspire assigns a port. So each
// binds 8080 whatever this host allocates, and 8080 is what AddKeycloak took
// above: they fight for it unless each is moved.
//
// Move Catalog's, with the same configuration keys the compose README uses for
// `dotnet run` — a higher provider is the only thing that overrides that file:
//
//     .WithEnvironment("Kestrel__Endpoints__Rest__Url", "http://localhost:5102")
//     .WithEnvironment("Kestrel__Endpoints__Grpc__Url", "http://localhost:8081")
//
// And note what WithReference cannot do here: the BFF's hop address is the
// literal http://catalog-api:8081 (§9.7, §15.4), so a reference does not
// re-point it. Aspire runs the BFF against whatever answers on that name.
//
// No seed runs under this sample, whose migrators set no Seed__Enabled: §14.3
// delivers seeded events only through §14.1's start order, and Catalog here
// waits on neither Ordering nor the BFF, so a seeded event would go unheard.
var catalog = WithPlatformIdentity(
    builder
        .AddProject<Projects.Catalog_Api>("catalog-api")
        .WithReference(catalogDb)
        .WaitFor(catalogDb)
        .WithReference(cache)
        .WithReference(coordination)
        .WithReference(mq)
        .WaitForCompletion(catalogMigrator)
        .WithEnvironment("Kestrel__Endpoints__Rest__Url", "http://localhost:5102")
        .WithEnvironment("Kestrel__Endpoints__Grpc__Url", "http://localhost:8081")
        .WithHttpHealthCheck("/health/ready"));
```

## E.9 §15: CI/CD and deployment

[§15](15-cicd-deployment.md) states each rule abstractly, with `<service>` and
`<Service>` standing for a service's lower-case and directory spellings. This
section holds the instances those placeholders stand for. Where a file already
holds a roster it is cited and not copied: the change-detection filters and the
image matrix are `.github/workflows/ci.yml`'s `changes` and `images` jobs, a
service's Dockerfiles sit beside its projects under `src/Services/`, its chart
is `deploy/helm/<service>/`, and the Compose units are `deploy/compose/`.

### E.9.1 The change filter and the proto-reaching filters

§15.1's sample filter is Ordering's: the shared anchor,
`src/Services/Ordering/**` and `tests/Ordering.*/**`. Every other service
repeats those three lines under its own key, and `.github/workflows/ci.yml`
holds the entry of each. A service whose tests load a Compose simulator or a
protocol document, Ordering among them, adds their paths there.

The two filters that reach into another service's tree:

| Filter | Extra path | Why |
|---|---|---|
| `bff` | `src/Services/Catalog/Catalog.Api/Protos/**`, `src/Services/Notifications/Notifications.Api/Protos/**`, `src/Services/Inventory/Inventory.Api/Protos/**` and `src/Services/Ordering/Ordering.Api/Protos/**` | Web.Bff compiles Catalog's `pricing.proto`, Notifications' `devices.proto` and `preferences.proto`, Inventory's `stock.proto` and Ordering's `regular_purchases.proto` as linked source files (§9.7) and its Dockerfile copies all four paths |
| `shipping` | `src/Services/Ordering/Ordering.Api/Protos/**` | Shipping's images copy Ordering's `Protos/` for the delivery-address contract, on the BFF's terms |

`tests/Ordering.*/**` covers `Ordering.TestSupport` as well as Ordering's three
test projects, so Ordering's test helpers do not belong to `shared`, and
touching Catalog's test data builders redeploys Catalog alone.

### E.9.2 The images

§15.2's sample Dockerfile is `src/Services/Ordering/Ordering.Api/Dockerfile`,
whose entry point is `Ordering.Api.dll`, and its migrator's is
`src/Services/Ordering/Ordering.Migrator/Dockerfile`, whose entry point is
`Ordering.Migrator.dll`. The `images` job's matrix lists the pair for Ordering
as `filter: ordering` with the images `ordering-api` and `ordering-migrator`;
every other service has its own pair there, and Notifications and Payments,
each with two hosts, three each (§15.2).

§15.2's conformance images are `payments-conformance`, built from
`tests/Payments.Conformance.Tests/Dockerfile` under `filter: conformance`,
`shipping-conformance`, built from `tests/Shipping.Conformance.Tests/Dockerfile`
under `filter: carrier-conformance`, and `notifications-conformance`, built from
`tests/Notifications.Conformance.Tests/Dockerfile` under
`filter: sms-conformance`. Each filter's paths are its Dockerfile's
inputs and no service's tree.

### E.9.3 The charts

§15.3's sample `values.yaml` is `deploy/helm/ordering/values.yaml`, the chart
of a service that has a database, a broker and Redis and calls no peer. Its
instances of the placeholders are:

| Value | Ordering's |
|---|---|
| `workload.name` | `ordering-api` |
| `image.api`, `image.migrator` | `ordering-api`, `ordering-migrator` |
| `database.connectionName` | `Ordering`, and `OrderingMigrator` in the hook |
| `database.runtimeSecretRef.name` | `ordering-database` |
| `database.migratorSecretRef.name` | `ordering-migrator-secret` |
| `broker.secretRef.name` | `ordering-rabbitmq` |
| `redis.secretRef.name` | `ordering-redis` |

It alone renders `priceHold`, the rules on how long an order's price is held, as a
ConfigMap of each release's own, mounted as a directory and left out of the pod's
checksum, so that changing them rolls no pod
([ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)).

Ordering calls no peer: Shipping reads its delivery address over the RPC
([ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)),
its prices come from a local projection (§6.4) and the rest goes over the
broker, so its `identity.clientCredentials` is `false`.

The reference domain's workers on the broker are Shipping's and Notifications'.
Each consumes from it and exposes no API, and each chart,
`deploy/helm/shipping/` and `deploy/helm/notifications/`, writes
`service.enabled: false` and `ingress.enabled: false` down.
`deploy/helm/shipping/values.yaml` is the instance of §15.3's worker fence.
Against Ordering, a worker differs by `service.enabled` alone among those two
keys. The Ingress is the gateway's alone; every API host and the BFF are
reached through the edge (§10.1, §10.2), and Notifications' API host through
the BFF. Receipts' maps one read (ADR-366), which a customer calls when they
want a receipt, so its chart, `deploy/helm/receipts/`, renders a Service and its
descriptor still declares `consume` alone. It runs two replicas without
an autoscaler, and an operator may not switch it off: ADR-104 has no row for
it, and the chart leaves it so because a receipt may be owed within a time only
the jurisdiction knows.

Exchange's chart, `deploy/helm/exchange/`, names no ERP as shipped, since the
umbrella carries every chart and a deployment may have none. The host then
starts without an address, a key or a grant, and the render gives it none; with
`erp.baseUrl` set it gives all three, the seller beside them, and the egress
([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
It runs two replicas without an autoscaler, and its descriptor declares
`consume` alone, as the routes are staff's and a rung would see no call of them.
An operator may not switch it off: ADR-104 has no row for it, and the chart
leaves it so because a stop ages every figure a location sells by.

Notifications' second host has its own chart, `deploy/helm/notifications-api/`
([ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)):
a Service on `http` for the probes and `grpc` for the BFF's hop (§10.10,
§10.11), an autoscaler as Catalog's, and the worker's database under the
worker's `connectionName` and runtime Secret, with no migrator image and no
Job. Its descriptor's `migratedBy` is `notifications`, the worker's release,
so the two roll in lockstep
([ADR-122](adr/ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md)).

Its fence admits `web-bff` on `grpc` and reaches, beyond the DNS and
telemetry every host reaches, the identity provider and the database; it
holds no broker account and no grant.

Payments' second host has its own chart too, `deploy/helm/payments-worker/`
([ADR-250](adr/ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)):
§15.3's worker fence on the API's database, under the API's
`connectionName` and runtime Secret, with no broker, no migrator image and
no Job. Its descriptor's `migratedBy` is `payments-api`, and it declares no
signal, so it rolls in place and climbs no rung.
Its fence admits no peer and reaches the identity provider, the database
and the payment provider, whose address and key it is given as the API is,
for the loop that asks about payments the provider has not reported on
([ADR-252](adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)).
It is suspendable, and mounts the switch file its two loops are named in.

`deploy/helm/shipping/` and `deploy/helm/notifications/` each set
`autoscaling.enabled: false` and `replicaCount: 3`, three for availability
across a node drain. What says three is too few is `shipping.shipments.overdue`
for Shipping and `notifications.overdue` for Notifications. The queue-backlog
rule of §13.6 watches each service's receive endpoint, and each one's consumers
only write a row: a `Pending` shipment or a cancellation for Shipping, a
`Pending` notification or an order record for Notifications. The replica-bound
work is the workers': Shipping's fulfilment and tracking passes, and
Notifications' send, push send and SMS status read workers. Shipping's gauge is
the wait of the rows a pass is due to claim and has not, by pass; Notifications'
is that wait over its notices, its push deliveries and its accepted texts at
once
([ADR-294](adr/ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)),
and `notifications.waiting`, by the step a row waits on, is the dependency's
wait beside it rather than the pass's. For Shipping and Notifications alike, the
backlog procedure of [`queue-backlog.md`](../runbooks/queue-backlog.md) is the
cue
([ADR-063](adr/ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md)),
and the ceiling is the carrier's, the relay's, the SMS provider's or a push
provider's rate limit rather than the queue's depth.

### E.9.4 The options a worker binds

`Shipping.Worker` and `Notifications.Worker` each register `CachingTokenClient`
and `ClientCredentialsHandler` in their own `Program.cs`, because each calls out
under a grant of its own, and so does `Exchange.Api` where a deployment names an
ERP ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
Without the binding, Web.Bff would request a token
with an empty scope and get 401s it would read as Catalog's fault.

Among the options types that earn a binding in the reference domain beyond
`Identity:Client`, E.9.5 giving their keys: `Mail` holds Notifications'
relay and its credential,
`Push` its apps, and `Fcm` and `Apns` each push provider and its signing key,
`Jurisdiction` holds the statutory windows and, for Notifications, the
language set and the time zone, `Ordering:Jurisdiction` holds the table of tax
rates, `Ordering:Pricing` what delivery costs, how a tip is taxed and who prices
what stands beside the goods,
`Ordering:Fulfilment` the packing step and its claim,
`Ordering:Amendment` the consent window and whether a supplement may be asked
for, `Ordering:PriceHold` how long a price is held and how long a customer has
to answer a higher one, `Ordering:Cart` how long an abandoned
cart of each kind is kept, `Ordering:SharedCart` how long an exchange of one
may take and `Saga` §9.6's waits,
`Payments:Reconciliation` the pace of the provider checks and the overdue
ages, `Payments:NotificationLog` how long the notification log is kept,
`Fiscal` (Receipts) who sells and how long a receipt is asked for,
`Exchange:Import` how often an ERP is read, and
`Fulfilment` (Shipping) and `Delivery` (Notifications) each hold the give-up age
of
[ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md).
`CarrierPacing` (Shipping) and `SendPacing` (Notifications) hold the pace of
the loops that wait on a third party, the SMS status reads among them
(ADR-294), each default the constant it
replaces and set by the stress run's override alone
([ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)).
They earn their binding because a run that measures the host must take the
third party's modelled rate out of it, and each lease is validated against the
pass it must outlive. The tempting counter-example is a `ServiceOptions`-shaped
bag of batch sizes, poll intervals and retry caps bound to an `Ordering`
section that no environment ever sets and nothing checks.

### E.9.5 The host-specific keys

§15.4's inventory holds the keys every host shares, the gateway's own and the
identity grant of a host that calls out. These are the keys one service's code
reads and §15.4 does not list, in the same columns. A row whose source reads *no
chart renders it* holds keys that each have a default in code, which §15.3
excepts from its rule that a key joins a chart
([ADR-343](adr/ADR-343-a-key-with-a-default-in-code-may-stay-out-of-the-charts-until-a-deployment-needs-another-value-2766.md)).
Of those, the `Saga`,
`CarrierPacing` and `SendPacing` rows are levers a Compose override alone sets,
and no chart gains them. The host refuses to start without a required one.

| Key | Kind | Source | Required |
|---|---|---|---|
| `Payments__DefaultChannel` | Config | ConfigMap | ✓ — **Payments only**; the channel a new intent is opened on where its order names none (ADR-234, ADR-434), and the host refuses to start unless it names a configured one |
| `Payments__Channels__default__BaseUrl` | Config | ConfigMap | ✓ — **Payments only**; the provider's address, and the host refuses to start without it for each channel it configures that states no `Kind`; `default` is what the flat chart keys render |
| `Payments__Channels__default__ApiKey` | Secret | External Secrets | ✓ — **Payments only**; the provider's credential, and the host refuses to start without it for each channel it configures that states no `Kind`; `default` is what the flat chart keys render |
| `Payments__Channels__default__NotificationSecret` | Secret | External Secrets | **Payments only**; what a channel signs its notifications with, and unset the host refuses every one (ADR-241), or refuses to start where the channel states a `Kind` |
| `Payments__Channels__default__NotificationSecretPrevious` | Secret | External Secrets | **Payments only**; stated only while the secret above is rotated (`docs/secrets.md`) |
| `Payments__Channels__default__ReturnUrl`, `Payments__Channels__default__Description`, `Payments__Channels__default__Locale` | Config | ConfigMap | **Payments only**; optional, told to the provider at a start (ADR-234) |
| `Payments__Channels__<name>__Kind` | Config | ConfigMap | **Payments only**; `on-delivery` for a channel with no provider, which then requires `NotificationSecret` and refuses `BaseUrl`, `ApiKey` and the three optional keys above; unset for every other channel, and the host refuses to start on any other value ([ADR-271](adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)) |
| `Payments__Channels__<name>__Offered` | Config | ConfigMap | **Payments only**; `false` for a channel kept for its open payments alone, which no new payment is opened on; offered where unset, and the host refuses to start on a value that is not a boolean, and on `false` for the default channel ([ADR-435](adr/ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)) |
| `Payments__Channels__<name>__*` | as the `default` rows above | as the `default` rows above | **Payments only**; every other channel carries the same keys under its own name, `BaseUrl` and `ApiKey` required for each that states no `Kind`, which the chart renders from `paymentProvider.channels` and the host reads as `Payments:Channels:<name>` ([ADR-251](adr/ADR-251-the-payments-chart-renders-every-configured-channel-from-paymentproviderchannels-amending-adr-234.md)) |
| `Payments__Notifications__PermitLimit`, `Payments__Notifications__AddressPermitLimit`, `Payments__Notifications__WindowSeconds` | Config | no chart renders it | **Payments only**; the ingress's windows for one sending address and for one channel's signed requests, defaulting in `NotificationIngressOptions` ([ADR-245](adr/ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md)) |
| `Payments__Reconciliation__PendingAge`, `Payments__Reconciliation__Tick`, `Payments__Reconciliation__ClaimBatchSize`, `Payments__Reconciliation__LeaseSeconds`, `Payments__Reconciliation__Interval`, `Payments__Reconciliation__MaxInterval`, `Payments__Reconciliation__CancelledGrace` | Config | no chart renders it | **Payments' worker only**; the pace a provider is asked at about payments it has not reported on, defaulting in `ReconciliationOptions`, and the host refuses to start on a pace it cannot run at (ADR-252) |
| `Payments__Reconciliation__RefundOverdueAge` | Config | no chart renders it | **Payments' worker only**; how long a refund may stay accepted before it is counted as overdue, defaulting in `ReconciliationOptions`, and the host refuses to start on one outside its bounds (ADR-260) |
| `Payments__Reconciliation__CollectionOverdueAge` | Config | no chart renders it | **Payments' worker only**; how long after its opening a payment due on delivery may go unreported before it is counted as overdue, defaulting in `ReconciliationOptions`, and the host refuses to start on one outside its bounds (ADR-281) |
| `Payments__NotificationLog__Retention` | Config | no chart renders it | **Payments' worker only**; how long the notification log keeps a row, defaulting in `NotificationLogOptions`, and the host refuses to start on one under its minimum (ADR-250) |
| `Ordering__Jurisdiction__Tax__PricesIncludeTax`, `__DefaultCategory`, `__Rates__<category>` | Config | Helm `jurisdiction.tax` → ConfigMap, empty as shipped and held so by the rollout ([ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)) | — **Ordering only**; the table each order line's tax rate is copied from ([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)), and absent, no line bears tax. The host refuses to start on a rate outside zero to one, or on rates with no default among them, and the render refuses the same tables |
| `Ordering__Pricing__Delivery__Charges__<currency>__Amount`, `__WaivedAbove`, `Ordering__Pricing__Delivery__TaxCategory`, `Ordering__Pricing__TipTaxCategory` | Config | Helm `pricing` → ConfigMap, empty as shipped, and its charges held so by the rollout ([ADR-346](adr/ADR-346-what-an-order-is-charged-beside-its-goods-is-a-chart-value-the-rollout-holds-empty-2493.md)) | — **Ordering only**; what delivery costs in each currency, the goods' amount above which it costs nothing, and what delivery and a tip are taxed as ([ADR-345](adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)). Absent, nothing is charged for delivery, and both are taxed at the table's default. The host refuses to start on an amount its currency cannot state, or on a category the tax table gives no rate |
| `Ordering__Pricing__Mode` | Config | ConfigMap, `External` where Helm `pricing.service.baseUrl` is stated ([ADR-348](adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)) | — **Ordering only**; `BuiltIn`, the default in `PricingOptions`, or `External` for a pricing service behind the neutral protocol ([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)). The host refuses to start on `External` beside any `Delivery` key above |
| `Ordering__Pricing__BaseUrl` | Config | Helm `pricing.service.baseUrl` → ConfigMap, empty as shipped and held so by the rollout (ADR-348) | Where the mode above is `External` — **Ordering only**; the pricing service's address, `https` outside Development |
| `Ordering__Pricing__ApiKey` | Secret | Helm `pricing.service.apiKeySecretRef` → External Secrets, where the address above is stated | Where the mode above is `External` — **Ordering only**; sent to the pricing service as a bearer credential |
| `Ordering__Fulfilment__PackingStep` | Config | no chart renders it | — **Ordering only**; whether a confirmed order waits in `Confirmed` for `MarkOrderPacked`, off by default in `OrderFulfilmentOptions` ([ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)) |
| `Ordering__Fulfilment__ClaimTimeout` | Config | no chart renders it | — **Ordering only**; how long a packer's claim lasts ([ADR-330](adr/ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)), defaulting in `OrderFulfilmentOptions`, and the host refuses to start on one that is not above zero |
| `Ordering__Amendment__ConsentTimeout` | Config | no chart renders it | — **Ordering only**; how long a customer has to answer a proposed amendment ([ADR-335](adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)), and then to pay for one they accepted ([ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)), defaulting in `OrderAmendmentOptions`, and the host refuses to start on one that is not above zero |
| `Ordering__Amendment__SupplementaryPayments` | Config | no chart renders it | — **Ordering only**; whether an amendment above the amount held is put to the customer with a payment to make, off by default in `OrderAmendmentOptions`, and switched on once every Payments, Ordering and `Web.Bff` replica runs its release ([ADR-379](adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)) |
| `Ordering__PriceHold__File` | Config | ConfigMap, the path the chart mounts Helm `priceHold` at | — **Ordering only**; the file `Ordering:PriceHold` is read from while the host runs, `Enabled`, `DefaultWindow`, `Rules`, `ConsentTimeout`, read as a new price is put to a customer, and `OverallLimit`, off by default in `PriceHoldRules`; the host refuses to start on rules outside their bounds or on a rule from any other source, and a reload that brings such a file keeps the rules last read ([ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)) |
| `Ordering__Cart__AbandonedAfter`, `__VisitorAbandonedAfter` | Config | no chart renders it | — **Ordering only**; how long a customer's cart and a visitor's are kept after their last change ([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md), [ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)), defaulting in `CartOptions`, and the host refuses to start on one that is not above zero |
| `Ordering__SharedCart__Window` | Config | no chart renders it | — **Ordering only**; how long the link to a shared cart works and is then said to have expired, and how long a returned copy waits ([ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)), defaulting in `SharedCartOptions`, and the host refuses to start on one that is not above zero |
| `Ordering__RegularPurchases__Window`, `__MinPurchaseDays`, `__RunningOutAhead` | Config | no chart renders it | — **Ordering only**; how far back orders are read for what a customer buys regularly and how long it is kept, on how many days a product is bought to count, and how long before its estimate it is running out ([ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)), defaulting in `RegularPurchaseOptions`, and the host refuses to start on one outside its bounds |
| `Saga__StockTimeoutDelay`, `__PaymentTimeoutDelay`, `__PaymentEndTimeoutDelay`, `__ConfirmationTimeoutDelay`, `__ReleaseTimeoutDelay`, `__DespatchTimeoutDelay` | Config | no chart renders it | — **Ordering only**; §9.6's waits, defaulting in `OrderFulfilmentTimeouts`, and the host refuses to start on one outside its bounds ([ADR-128](adr/ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md), and for the first [ADR-418](adr/ADR-418-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)) |
| `CarrierPacing__*` | Config | no chart renders it | — **Shipping's worker only**; the pace of the loops that wait on the carrier, defaulting in `CarrierPacingOptions` and set by the stress run's override alone, and the host refuses to start on a lease a pass can outlive ([ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)) |
| `SendPacing__*` | Config | no chart renders it | — **Notifications' worker only**; the pace of the send, push and SMS status loops, defaulting in `SendPacingOptions`, on the terms of the row above |
| `Assistant__*`, but for the two keys §15.4 lists | Config | no chart renders it | — **Web.Bff's assistant release only**; the model, its effort, the limits per customer, per conversation and per host, and the fridge scan, which is off, defaulting in `AssistantOptions`; with `Assistant__PhotoScan` on and a real provider, `Assistant__PhotoRetentionDays` is required ([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md), [ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md), [ADR-204](adr/ADR-204-the-bffs-assistant-caps-daily-tokens-bounds-event-streams-and-sizes-its-caller-limit-1970-1972.md)) |
| `Carrier__BaseUrl` | Config | Helm `carrier.baseUrl` → ConfigMap | ✓ — **Shipping only**; the carrier's address, and the host refuses to start without it |
| `Carrier__ApiKey` | Secret | Helm `carrier.apiKeySecretRef` → External Secrets | ✓ — **Shipping only**; the carrier's credential, and the host refuses to start without it |
| `Fiscal__BaseUrl` | Config | Helm `fiscal.baseUrl` → ConfigMap | ✓ — **Receipts only**; the fiscal channel's address ([ADR-357](adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)), and the host refuses to start without it |
| `Fiscal__ApiKey` | Secret | Helm `fiscal.apiKeySecretRef` → External Secrets | ✓ — **Receipts only**; the channel's credential, and the host refuses to start without it |
| `Fiscal__Channels__<name>__BaseUrl`, `Fiscal__Channels__<name>__ApiKey` | as the two rows above | Helm `fiscal.channels` | **Receipts only**; a further fiscal channel, both keys required for each one named ([ADR-363](adr/ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)) |
| `Fiscal__ByPaymentChannel__<payment channel>` | Config | Helm `fiscal.byPaymentChannel` → ConfigMap, empty as shipped | — **Receipts only**; the fiscal channel that payment channel's sales go to, `default` where none is stated, and the host refuses to start on one it does not configure (ADR-363) |
| `Fiscal__PaymentMeans__<payment channel>` | Config | Helm `fiscal.paymentMeans` → ConfigMap, empty as shipped | — **Receipts only**; the code a receipt states that channel's payments by, and none where it is not stated (ADR-363) |
| `Fiscal__SellerName`, `Fiscal__SellerTaxId` | Config | Helm `fiscal.sellerName`, `fiscal.sellerTaxId` → ConfigMap | ✓ — **Receipts only**; the seller every receipt names, and the host refuses to start without both |
| `Fiscal__GiveUpAge` | Config | Helm `fiscal.giveUpAge` → ConfigMap, where it is stated | — **Receipts only**; how long after the first try a receipt no channel answers for is given up, defaulting in `FiscalOptions`, and the host refuses to start on one outside its bounds |
| `Jurisdiction__ReceiptRetention` | Config | Helm `jurisdiction.receiptRetention` → ConfigMap | ✓ — **Receipts only**; ADR-053's statutory window for an order's record here and its receipts, and the host refuses to start without it |
| `Exchange__Mode` | Config | ConfigMap, `Http` where Helm `erp.baseUrl` is set and otherwise absent | — **Exchange only**; `Off`, the default, or `Http` for a connector, and the host refuses to start on any other ([ADR-368](adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)) |
| `Exchange__BaseUrl`, `Exchange__Seller`, `Exchange__Catalog__BaseUrl`, `Exchange__Inventory__BaseUrl` | Config | Helm `erp.baseUrl`, `erp.seller`, `erp.catalogBaseUrl`, `erp.inventoryBaseUrl` → ConfigMap | Where the mode above is `Http` — **Exchange only**; the connector's address, `https` outside Development, the seller it imports for, and the two owners' addresses |
| `Exchange__ApiKey` | Secret | Helm `erp.apiKeySecretRef` → External Secrets | Where the mode above is `Http` — **Exchange only**; sent to the connector as a bearer credential |
| `Exchange__Import__ProductsInterval`, `__PricesInterval`, `__StockInterval`, `__FullAt`, `__FullAfterOutage` | Config | No chart renders them | — **Exchange only**; how often each flow is read, when each day everything is, and the outage after which it is, defaulting in `ImportOptions`, and the host refuses to start on an interval outside its bounds |
| `AddressSource__BaseUrl` | Config | Helm `addressSource.baseUrl` → ConfigMap | ✓ — **Shipping only**; the owner's address for [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s read, and the host refuses to start without it |
| `Jurisdiction__AddressRetention` | Config | Helm `jurisdiction.addressRetention` → ConfigMap | ✓ — **Shipping only**; ADR-053's statutory window for a delivery address, and the host refuses to start without it |
| `Jurisdiction__TrackingRetention` | Config | Helm `jurisdiction.trackingRetention` → ConfigMap | ✓ — **Shipping only**; ADR-053's statutory window for a shipment's tracking events, and the host refuses to start without it |
| `Fulfilment__GiveUpAge` | Config | Helm `fulfilment.giveUpAge` → ConfigMap, defaulted in the chart | ✓ — **Shipping only**; [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s give-up age for a pending shipment, and [ADR-054](adr/ADR-054-a-shipment-stops-waiting-on-its-carrier-at-an-age.md)'s for an unanswered cancellation; the host refuses to start without it |
| `Privacy__Responders__0…n` | Config | Helm `privacy.responders` → ConfigMap | ✓ — **Privacy only**; [ADR-092](adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)'s holders, read once when a request is raised and stored on it, and the host refuses to start without one, on a repeated name, or on one that is not a lower-case name of letters, digits and hyphens |
| `Privacy__CompletionSlo` | Config | Helm `privacy.completionSlo` → ConfigMap | ✓ — **Privacy only**; how long a request may stay open before it is overdue, the adopter's reading of the law (ADR-053), and the host refuses to start without it |
| `Privacy__WorkerResponders__0…n` | Config | Helm `privacy.workerResponders` → ConfigMap, empty as shipped and held so by the rollout ([ADR-287](adr/ADR-287-a-workers-holders-and-retention-limit-are-privacy-chart-values-held-empty-by-adr-126-2512.md)) | — **Privacy only**; the holders of a worker's data, held to the same rule as the customer's, and absent, a request about a worker is refused |
| `Privacy__WorkerRetentionLimit` | Config | Helm `privacy.workerRetentionLimit` → ConfigMap, required once a worker's holder is named | — **Privacy only**; how long after a request about a worker a holder may keep a record, the adopter's reading of the law (ADR-053), `00:00:00` for none; the host refuses to start without it once a worker's holder is named ([ADR-289](adr/ADR-289-an-unset-workers-retention-limit-is-refused-at-start-once-a-workers-holder-is-named-2584-amending-adr-287.md)), and on one past `ErasureRequest.MaxRetentionLimit` or over zero with no holder named |
| `Mail__Host` | Config | Helm `mail.host` → ConfigMap | ✓ — **Notifications only**; the relay's host name, and the host refuses to start without it |
| `Mail__Port` | Config | Helm `mail.port` → ConfigMap, defaulted in the chart | ✓ — **Notifications only**; the relay's submission port |
| `Mail__From` | Config | Helm `mail.from` → ConfigMap | ✓ — **Notifications only**; the one sender every message carries, and the domain each `Message-ID` is minted under |
| `Mail__Security` | Config | Helm `mail.security` → ConfigMap, which admits `StartTls` alone | ✓ — **Notifications only**; `StartTls` or `None`, and `None` refuses to start outside Development |
| `Mail__UserName` | Config | Helm `mail.userName` → ConfigMap | ✓ **outside Development** — **Notifications only**; set with the password or not at all |
| `Mail__Password` | Secret | Helm `mail.passwordSecretRef` → External Secrets | ✓ **outside Development** — **Notifications only**; the relay's credential, and absent in Compose, where the sink takes unauthenticated submission |
| `ProductImages__Store__Endpoint`, `__Bucket`, `__Region`, `__PathStyle` | Config | Helm `objectStore.*` → ConfigMap | ✓ — **Web.Bff's main release and Catalog only**, the assistant's release registering no signer ([ADR-223](adr/ADR-223-the-assistants-release-runs-under-assistantonly-holding-no-broker-account-and-no-store-pair-2166-item-14.md)); the object store of [ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md), refused at start when missing. The BFF's endpoint is the address a client reaches, since it signs the URL the client uploads to, and Catalog's is the one that service reaches |
| `ProductImages__Store__PublicBaseUrl` | Config | Helm `objectStore.publicBaseUrl` → ConfigMap | ✓ — **Catalog only**; where `products/` is served from, the absolute base every stored image URL is built from (its scheme is [E.6.11](#e611-the-product-image-upload)'s rule), and short enough that it and the longest destination key fit a stored image URL ([E.6.11](#e611-the-product-image-upload)) |
| `Push__Apps__0…n__AppId`, `__Platform` | Config | Helm `push.apps` → ConfigMap, empty in the BFF's two charts and Notifications' | — **Web.Bff's two releases and Notifications' worker**; the worker registers a provider for each platform the list names, and writes a push notice only once it names an app, since no device row can exist before, for an order event beside its mail notice and for a reminder where its customer has push on (ADR-364); the three charts state the same list. The rollout refuses the notifications release while the list names an app and either track serves a revision from before push deliveries landed, whose workers claim a push notice as mail ([ADR-126](adr/ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)), so the first app is named once a release from push deliveries onward is the stable track. Each entry is one of [ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)'s apps, each an app id and its platform, which a registration must match (§10.10). The host refuses an app id named twice or a platform outside `fcm` and `apns` at start, and an empty list refuses every registration |
| `ProductImages__Store__AccessKey`, `__SecretKey` | Secret | Helm `objectStore.secretRef` → External Secrets | ✓ — **Web.Bff's main release and Catalog only**, as above; one pair per host, never shared: the BFF's writes `uploads/` and nothing else, and Catalog's reads `uploads/` and writes `products/` (§10.8) |
| `ContactSource__BaseUrl` | Config | Helm `contactSource.baseUrl` → ConfigMap | ✓ — **Notifications only**; Keycloak's address for [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s contact read, HTTPS outside Development, and the host refuses to start without it |
| `ContactSource__Realm` | Config | Helm `contactSource.realm` → ConfigMap, defaulted in the chart | ✓ — **Notifications only**; the realm whose users are read, the one that issues this host's token, and the host refuses to start without it |
| `Jurisdiction__Languages__0…n` | Config | Helm `jurisdiction.languages` → ConfigMap | ✓ — **Notifications only**; ADR-053's language set, in the order a message in every language shows them; the host refuses to start unless every language has every template and a culture |
| `Jurisdiction__TimeZone` | Config | Helm `jurisdiction.timeZone` → ConfigMap | ✓ — **Notifications only**; the IANA zone a customer's dates are rendered in, resolved at start, so a zone the image does not know refuses the host |
| `Jurisdiction__LogRetention` | Config | Helm `jurisdiction.logRetention` → ConfigMap | ✓ — **Notifications only**; ADR-053 rule 4's statutory window for the record of a send, and the host refuses to start without it |
| `Jurisdiction__ContactRetention` | Config | Helm `jurisdiction.contactRetention` → ConfigMap | ✓ — **Notifications only**; ADR-052's contact row's window, refused at start when shorter than `ContactOptions.StaleCeiling` |
| `Jurisdiction__OrderRetention` | Config | Helm `jurisdiction.orderRetention` → ConfigMap | ✓ — **Notifications only**; the order record's window, and the host refuses to start without it |
| `Jurisdiction__ConsentRetention` | Config | Helm `jurisdiction.consentRetention` → ConfigMap | ✓ — **Notifications' worker only**; [ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)'s statutory window for a consent entry once it stops being current, kept longer while a kept send names it or the entry it ended, and the host refuses to start without it |
| `Jurisdiction__Required__0…n` | Config | Helm `jurisdiction.required` → ConfigMap, in both Notifications charts | ✓ **in the chart** — **Notifications only, both hosts**; ADR-120's topic/channel pairs the deployment is obliged to send, which take no preference. The charts refuse it unstated and take `[]` as none; a host reads it absent as none, since configuration binds no key for an empty list, and refuses a pair outside the vocabulary or the service class at start, and the worker an SMS pair while no SMS provider is named. The reference values require the email of every order event but `order-amendment-proposed`, `order-price-proposed` and `order-price-lowered`, which no preference switches off whatever this lists; `running-out`, a reminder, may not be listed (ADR-364) |
| `Fcm__BaseUrl`, `__TokenUri` | Config | Helm `fcm.baseUrl`, `fcm.tokenUri` → ConfigMap, defaulted in the chart to Google's | ✓ **while an `fcm` app is named** — **Notifications' worker only**; FCM's API and the token endpoint the signed assertion is exchanged at, HTTPS outside Development |
| `Fcm__ProjectId`, `__ClientEmail` | Config | Helm `fcm.projectId`, `fcm.clientEmail` → ConfigMap | ✓ **while an `fcm` app is named** — **Notifications' worker only**; the Firebase project sent to and the service account the assertion is issued by |
| `Fcm__PrivateKey` | Secret | Helm `fcm.privateKeySecretRef` → External Secrets | ✓ **outside Development, while an `fcm` app is named** — **Notifications' worker only**; the service account's RSA key, generated by the worker in Development and absent in Compose |
| `Apns__BaseUrl` | Config | Helm `apns.baseUrl` → ConfigMap, defaulted in the chart to Apple's production host | ✓ **while an `apns` app is named** — **Notifications' worker only**; HTTPS and HTTP/2 outside Development |
| `Apns__TeamId`, `__KeyId` | Config | Helm `apns.teamId`, `apns.keyId` → ConfigMap | ✓ **while an `apns` app is named** — **Notifications' worker only**; the provider token's issuer and its signing key's id |
| `Apns__PrivateKey` | Secret | Helm `apns.privateKeySecretRef` → External Secrets | ✓ **outside Development, while an `apns` app is named** — **Notifications' worker only**; the team's P-256 signing key, generated by the worker in Development and absent in Compose |
| `Sms__BaseUrl` | Config | Helm `sms.baseUrl` → ConfigMap, empty in the chart ([ADR-285](adr/ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)) | — **Notifications' worker only**; the SMS provider's address, HTTPS outside Development. Set with the key or not at all, and absent, the deployment sends no SMS. The rollout refuses the release while it names a provider and either track serves a revision from before SMS deliveries, whose workers claim an SMS notice as mail ([ADR-126](adr/ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)) |
| `Sms__ApiKey` | Secret | Helm `sms.apiKeySecretRef` → External Secrets, rendered only while `sms.baseUrl` names a provider | — **Notifications' worker only**; the key the provider knows this host by, set with the address or not at all |
| `Sms__Fallback__BaseUrl` | Config | Helm `sms.fallback.baseUrl` → ConfigMap, empty in the chart ([ADR-297](adr/ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)) | — **Notifications' worker only**; a second SMS provider's address, on `Sms__BaseUrl`'s terms, which a text the first reports failed is handed to ([ADR-296](adr/ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)). Set with its key or not at all, and the host refuses to start with it and no first, or with the first's address again; the chart refuses it with no first. The rollout refuses the release while it names a provider and either track serves a revision from before the hand-on, whose workers end a handed-on text on the first's word ([ADR-126](adr/ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)) |
| `Sms__Fallback__ApiKey` | Secret | Helm `sms.fallback.apiKeySecretRef` → External Secrets, rendered only while `sms.fallback.baseUrl` names a provider | — **Notifications' worker only**; the key the second provider knows this host by, set with its address or not at all |
| `Delivery__GiveUpAge` | Config | Helm `delivery.giveUpAge` → ConfigMap, defaulted in the chart | ✓ — **Notifications only**; [ADR-052](adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s give-up age for a notification still pending, past which it is undeliverable with the reason `NotificationReasons.GaveUp`; the host refuses to start without it, or with one longer than `RetentionPolicy.InboxWindow` |

---

[← Appendix D](appendix-d-type-inventory.md) · [Index](README.md)
