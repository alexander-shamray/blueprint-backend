using Microsoft.Extensions.Options;
using Privacy.Application.ErasureRequests;
using Privacy.Domain.ErasureRequests;
using Privacy.Infrastructure.Messaging;
using Privacy.Infrastructure.Observability;
using Privacy.Infrastructure.Persistence;
using Privacy.Infrastructure.Sweep;
using Common.Application;
using Common.Contracts;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Redis;
using Common.Infrastructure.Transport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Privacy.Infrastructure;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddPrivacyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ADR-079, before any connection below is opened.
        services.AddTransportSecurity();

        // §7.1's runtime key, data plane only. EnableTransientRetry is what makes §6.3's
        // CreateExecutionStrategy a real retry rather than a no-op.
        services.AddDbContext<PrivacyDbContext>(o =>
            o.UseSqlServer(
                configuration.GetConnectionString("Privacy"),
                sql => sql.EnableTransientRetry()));

        // §9.5's inbox filter names DbContext. An alias, not AddScoped<DbContext, PrivacyDbContext>(): a second
        // context would commit the inbox row outside the handler's transaction.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<PrivacyDbContext>());

        // Each layer scans itself (§6.2).
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();                     // §6.3

        // §5.6's repository for ADR-092's one aggregate.
        services.AddScoped<IErasureRequestRepository, ErasureRequestRepository>();

        // ADR-092's holders and service level, bound beside the handler that reads them (§15.4); a missing or
        // impossible one refuses the host.
        services
            .AddOptions<PrivacyOptions>()
            .BindConfiguration(PrivacyOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PrivacyOptions>, PrivacyOptionsValidator>();

        // §8.5's durable half, on the DbContext alias above and so in EfUnitOfWork's transaction. Its loss
        // fails the first command, not startup: ValidateOnBuild never builds TransactionBehavior's open generic.
        services.AddScoped<IIdempotencyMarkerStore, EfIdempotencyMarkerStore>();

        // §7.5's two halves, scoped because the context they share is.
        services.AddScoped<IDomainEventCollector, EfDomainEventCollector>();
        services.AddScoped<IIntegrationEventPublisher, OutboxPublisher>();

        // One local, so the tables of §9.4, §9.5 and §8.5 cannot name different schemas.
        const string schema = "privacy";
        services.AddSingleton(new OutboxTable(schema));
        services.AddSingleton(new InboxTable(schema));
        services.AddSingleton(new IdempotencyMarkerTable(schema));

        // Registered rather than const: §9.5 says to check the inbox window against the broker's redelivery limits.
        services.AddSingleton(new RetentionPolicy());

        // The persisted type names (§9.4). The map is built lazily, so MessageTypeMapValidator is what fails
        // the host on a duplicate FullName rather than the first message.
        // The contracts' assembly and this service's own, which holds its domain events (§9.4).
        services.AddSingleton(
            new MessageTypeSource(typeof(IIntegrationEvent).Assembly, typeof(ErasureRequest).Assembly));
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
            new SqlConnectionStringBuilder(configuration.GetConnectionString("Privacy"))
            {
                ConnectTimeout = OutboxStats.ConnectTimeoutSeconds
            }.ConnectionString;

        services.AddSingleton<IOutboxStats>(sp =>
            new OutboxStats(new SqlConnectionFactory(metricsConnectionString), sp.GetRequiredService<OutboxTable>()));
        services.AddSingleton(new OutboxMeter("Privacy.Outbox"));
        services.AddSingleton<OutboxMetrics>();

        // ADR-092's silence made visible: who has not answered an overdue request, on the same bounded connection.
        services.AddSingleton<IErasureStats>(
            sp => new ErasureStats(
                new SqlConnectionFactory(metricsConnectionString),
                sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ErasureMetrics>();

        // Resolves the metrics classes at start, before the bus and the dispatcher, so every instrument
        // exists before the first message (§13.6).
        services.AddHostedService<MetricsInitialiser>();

        // §8's two connections, one call by design (§8.2). Both strings are read eagerly, so a missing key
        // stops the host.
        services.AddRedisConnections(configuration);

        // The bus (§9). AddMassTransit registers its own readiness check.
        services.AddMassTransitMessaging(configuration);

        // What wakes §9.4's loop at a commit, on the context and checked at start (ADR-228).
        services.AddOutboxWake<PrivacyDbContext>();

        // The poll loop of §9.4, by AddHostedService<T> because §12.4's fixture removes it by ImplementationType.
        // After the bus and before the purge: hosted services stop in reverse, so it drains into a live transport.
        services.AddHostedService<OutboxDispatcher>();

        // ADR-092's sweep for a request past its due time, by implementation type so §12.4's fixture can drive it.
        services.AddHostedService<OverdueSweepService>();

        // The one retention service §9.5 asks for, registered last so it is stopped first.
        services.AddHostedService<RetentionPurgeService>();

        // §6.5's read side, a singleton as E.2.6's sample has it, on §7.1's runtime key.
        services.AddSingleton<IDbConnectionFactory>(
            new SqlConnectionFactory(configuration.GetConnectionString("Privacy")!));

        // Readiness (§13.5). Both Redis rows: AbortOnConnectFail is false, and §8.1 puts the two instances on
        // different servers.
        services
            .AddHealthChecks()
            .AddSqlServer(configuration.GetConnectionString("Privacy")!, name: "sql", tags: ["ready"])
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
