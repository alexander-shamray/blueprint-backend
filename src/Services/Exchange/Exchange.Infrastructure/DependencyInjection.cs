using Exchange.Application.Flows;
using Exchange.Application.Journal;
using Exchange.Application.Sales;
using Exchange.Domain.Flows;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.Infrastructure.Messaging;
using Exchange.Infrastructure.Observability;
using Exchange.Infrastructure.Persistence;
using Common.Application;
using Common.Contracts;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Transport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Exchange.Infrastructure;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddExchangeInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ADR-079, before any connection below is opened.
        services.AddTransportSecurity();

        // §7.1's runtime key, data plane only. EnableTransientRetry is what makes §6.3's
        // CreateExecutionStrategy a real retry rather than a no-op.
        services.AddDbContext<ExchangeDbContext>(o =>
            o.UseSqlServer(
                configuration.GetConnectionString("Exchange"),
                sql => sql.EnableTransientRetry()));

        // §9.5's inbox filter names DbContext. An alias, not AddScoped<DbContext, ExchangeDbContext>(): a second
        // context would commit the inbox row outside the handler's transaction.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<ExchangeDbContext>());

        // Each layer scans itself (§6.2).
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();                     // §6.3

        // §5.6's two repositories, and the statements a unit of work runs beside them (ADR-368, ADR-370).
        services.AddScoped<IImportFlowRepository, ImportFlowRepository>();
        services.AddScoped<ISaleOrderRepository, SaleOrderRepository>();
        services.AddScoped<ISaleLanes, SqlSaleLanes>();
        services.AddScoped<ISoldProducts, SqlSoldProducts>();
        services.AddScoped<IImportJournal, SqlImportJournal>();
        services.AddScoped<ImportLease>();
        services.AddScoped<IImportLease>(sp => sp.GetRequiredService<ImportLease>());

        // §8.5's durable half, on the DbContext alias above and so in EfUnitOfWork's transaction. Its loss
        // fails the first command, not startup: ValidateOnBuild never builds TransactionBehavior's open generic.
        services.AddScoped<IIdempotencyMarkerStore, EfIdempotencyMarkerStore>();

        // No Redis: no command here claims a §8.5 key, yet RetentionPurgeService asks the store (ADR-039).
        services.AddSingleton<IIdempotencyStore, NoClaimsIdempotencyStore>();

        // §7.5's two halves, scoped because the context they share is.
        services.AddScoped<IDomainEventCollector, EfDomainEventCollector>();
        services.AddScoped<IIntegrationEventPublisher, OutboxPublisher>();

        // One local, so the tables of §9.4, §9.5 and §8.5 cannot name different schemas.
        const string schema = "exchange";
        services.AddSingleton(new OutboxTable(schema));
        services.AddSingleton(new InboxTable(schema));
        services.AddSingleton(new IdempotencyMarkerTable(schema));

        // Registered rather than const: §9.5 says to check the inbox window against the broker's redelivery limits.
        services.AddSingleton(new RetentionPolicy());

        // The persisted type names (§9.4). The map is built lazily, so MessageTypeMapValidator is what fails
        // the host on a duplicate FullName rather than the first message.
        // IIntegrationEvent stands in for §9.4's Broker anchor, as this service publishes no contract (ADR-370).
        services.AddSingleton(
            new MessageTypeSource(typeof(IIntegrationEvent).Assembly, typeof(ImportFlow).Assembly));
        services.AddSingleton(sp =>
        {
            MessageTypeSource source = sp.GetRequiredService<MessageTypeSource>();
            return new MessageTypeMap(source.Assemblies, source.Aliases, source.WrittenNames);
        });
        services.AddHostedService<MessageTypeMapValidator>();

        // The payload format (§9.4); a value object on a domain event registers its converter here (§12.4).
        services.AddSingleton<OutboxJson>();

        // §13.3's messaging instruments; the class owns the list.
        services.AddSingleton<MessagingMetrics>();

        // §13.6's per-lane gauges, singletons because the Meter holds their callbacks. OutboxStats gets its
        // own factory on the runtime key (§7.1), so its bounded connect timeout reaches no query path.
        string metricsConnectionString =
            new SqlConnectionStringBuilder(configuration.GetConnectionString("Exchange"))
            {
                ConnectTimeout = OutboxStats.ConnectTimeoutSeconds
            }.ConnectionString;

        services.AddSingleton<IOutboxStats>(sp =>
            new OutboxStats(new SqlConnectionFactory(metricsConnectionString), sp.GetRequiredService<OutboxTable>()));
        services.AddSingleton(new OutboxMeter("Exchange.Outbox"));
        services.AddSingleton<OutboxMetrics>();
        services.AddSingleton<ImportMetrics>();
        services.AddSingleton<ExportMetrics>();

        // §13.6's state of the exchange, on the same bounded connection for OutboxStats' reason.
        services.AddSingleton<IExchangeStats>(sp => new ExchangeStats(
            new SqlConnectionFactory(metricsConnectionString),
            sp.GetRequiredService<IOptions<ImportOptions>>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ExchangeMetrics>();

        // Resolves the metrics classes at start, before the bus and the dispatcher, so every instrument
        // exists before the first message (§13.6).
        services.AddHostedService<MetricsInitialiser>();

        // The bus (§9). AddMassTransit registers its own readiness check.
        services.AddMassTransitMessaging(configuration);

        // What wakes §9.4's loop at a commit, on the context and checked at start (ADR-228).
        services.AddOutboxWake<ExchangeDbContext>();

        // The poll loop of §9.4, by AddHostedService<T> because §12.4's fixture removes it by ImplementationType.
        // After the bus and before the purge: hosted services stop in reverse, so it drains into a live transport.
        services.AddHostedService<OutboxDispatcher>();

        // The one retention service §9.5 asks for, registered last so it is stopped first.
        services.AddHostedService<RetentionPurgeService>();

        // §6.5's read side, a singleton as E.2.6's sample has it, on §7.1's runtime key.
        services.AddSingleton<IDbConnectionFactory>(
            new SqlConnectionFactory(configuration.GetConnectionString("Exchange")!));

        // Readiness (§13.5).
        services
            .AddHealthChecks()
            .AddSqlServer(configuration.GetConnectionString("Exchange")!, name: "sql", tags: ["ready"]);

        return services;
    }
}
