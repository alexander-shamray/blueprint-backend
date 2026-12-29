using System.Text.Json.Serialization;
using Common.Infrastructure.Transport;
using Ordering.Application.Carts;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Privacy;
using Ordering.Application.RegularPurchases;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Ordering.Infrastructure.Carts;
using Ordering.Infrastructure.Messaging;
using Ordering.Infrastructure.Observability;
using Ordering.Infrastructure.Persistence;
using Ordering.Infrastructure.PriceHold;
using Ordering.Infrastructure.Pricing;
using Ordering.Infrastructure.Projections;
using Ordering.Infrastructure.RegularPurchases;
using Common.Application;
using Common.Contracts;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Processes;
using Common.Infrastructure.Redis;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ordering.Infrastructure;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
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
}
