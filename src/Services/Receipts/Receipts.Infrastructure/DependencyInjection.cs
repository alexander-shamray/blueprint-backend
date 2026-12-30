using Receipts.Application.Privacy;
using Receipts.Domain.Orders;
using Receipts.Infrastructure.Fiscal;
using Receipts.Infrastructure.Messaging;
using Receipts.Infrastructure.Observability;
using Receipts.Infrastructure.Persistence;
using Receipts.Infrastructure.Retention;
using Common.Application;
using Common.Contracts.Receipts.V1;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Transport;
using Common.Infrastructure.Validation;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Receipts.Infrastructure;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddReceiptsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ADR-079, before any connection below is opened.
        services.AddTransportSecurity();

        // §7.1's runtime key, data plane only. EnableTransientRetry is what makes §6.3's
        // CreateExecutionStrategy a real retry rather than a no-op.
        services.AddDbContext<ReceiptsDbContext>(o =>
            o.UseSqlServer(
                configuration.GetConnectionString("Receipts"),
                sql => sql.EnableTransientRetry()));

        // §9.5's inbox filter names DbContext. An alias, not AddScoped<DbContext, ReceiptsDbContext>(): a second
        // context would commit the inbox row outside the handler's transaction.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<ReceiptsDbContext>());

        // Each layer scans itself (§6.2).
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();                     // §6.3

        // §5.6's one repository, explicit, since the scan above reads only the pluggable interfaces.
        services.AddScoped<IOrderRecordRepository, OrderRecordRepository>();

        // §11.7's erasure: the store it writes, its audit rows, what a packing asks of them, and the report.
        services.AddScoped<IReceiptsPersonalDataStore, SqlReceiptsPersonalDataStore>();
        services.AddScoped<IPersonalDataErasureRepository, PersonalDataErasureRepository>();
        services.AddScoped<IErasedSubjects, SqlErasedSubjects>();
        services.AddScoped<IErasureReporter, ErasureReporter>();

        // §8.5's durable half, on the DbContext alias above and so in EfUnitOfWork's transaction. Its loss
        // fails the first command, not startup: ValidateOnBuild never builds TransactionBehavior's open generic.
        services.AddScoped<IIdempotencyMarkerStore, EfIdempotencyMarkerStore>();

        // No Redis: no command here claims a §8.5 key, yet RetentionPurgeService asks the store (ADR-039).
        services.AddSingleton<IIdempotencyStore, NoClaimsIdempotencyStore>();

        // §7.5's two halves, scoped because the context they share is.
        services.AddScoped<IDomainEventCollector, EfDomainEventCollector>();
        services.AddScoped<IIntegrationEventPublisher, OutboxPublisher>();

        // One local, so the tables of §9.4, §9.5 and §8.5 cannot name different schemas.
        const string schema = "receipts";
        services.AddSingleton(new OutboxTable(schema));
        services.AddSingleton(new InboxTable(schema));
        services.AddSingleton(new IdempotencyMarkerTable(schema));

        // Registered rather than const: §9.5 says to check the inbox window against the broker's redelivery limits.
        services.AddSingleton(new RetentionPolicy());

        // The persisted type names (§9.4). The map is built lazily, so MessageTypeMapValidator is what fails
        // the host on a duplicate FullName rather than the first message.
        services.AddSingleton(
            new MessageTypeSource(typeof(ReceiptIssued).Assembly, typeof(OrderRecord).Assembly));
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
            new SqlConnectionStringBuilder(configuration.GetConnectionString("Receipts"))
            {
                ConnectTimeout = OutboxStats.ConnectTimeoutSeconds
            }.ConnectionString;

        services.AddSingleton<IOutboxStats>(sp =>
            new OutboxStats(new SqlConnectionFactory(metricsConnectionString), sp.GetRequiredService<OutboxTable>()));
        services.AddSingleton(new OutboxMeter("Receipts.Outbox"));
        services.AddSingleton<OutboxMetrics>();

        // §13.6's overdue receipts, on the same bounded connection for OutboxStats' reason.
        services.AddSingleton<IReceiptStats>(sp => new ReceiptStats(
            new SqlConnectionFactory(metricsConnectionString),
            sp.GetRequiredService<IOptions<FiscalOptions>>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ReceiptMetrics>();

        // Resolves the metrics classes at start, before the bus and the dispatcher, so every instrument
        // exists before the first message (§13.6).
        services.AddHostedService<MetricsInitialiser>();

        // The bus (§9), on Wolverine as a trial, with the readiness check it registers.
        services.AddWolverineMessaging(configuration);

        // What wakes §9.4's loop at a commit, on the context and checked at start (ADR-228).
        services.AddOutboxWake<ReceiptsDbContext>();

        // The poll loop of §9.4, by AddHostedService<T> because §12.4's fixture removes it by ImplementationType.
        // After the bus and before the purge: hosted services stop in reverse, so it drains into a live transport.
        services.AddHostedService<OutboxDispatcher>();

        // ADR-053's window, bound beside the service that applies it (§15.4); a missing or impossible one refuses the
        // host at start.
        services
            .AddOptions<ReceiptsJurisdictionOptions>()
            .BindConfiguration(ReceiptsJurisdictionOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<ReceiptsJurisdictionOptions>,
            AnnotatedOptionsValidator<ReceiptsJurisdictionOptions>>();
        services.AddHostedService<ReceiptsRetentionService>();

        // The one retention service §9.5 asks for, after the dispatcher and so stopped before it.
        services.AddHostedService<RetentionPurgeService>();

        // §6.5's read side, a singleton as E.2.6's sample has it, on §7.1's runtime key.
        services.AddSingleton<IDbConnectionFactory>(
            new SqlConnectionFactory(configuration.GetConnectionString("Receipts")!));

        // Readiness (§13.5).
        services
            .AddHealthChecks()
            .AddSqlServer(configuration.GetConnectionString("Receipts")!, name: "sql", tags: ["ready"]);

        return services;
    }
}
