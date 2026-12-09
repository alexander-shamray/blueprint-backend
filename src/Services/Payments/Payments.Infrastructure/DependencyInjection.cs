using Common.Infrastructure.Transport;
using Payments.Application;
using Payments.Application.Orders;
using Payments.Application.Privacy;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Refunds;
using Payments.Infrastructure.Messaging;
using Payments.Infrastructure.Observability;
using Payments.Infrastructure.Persistence;
using Payments.Infrastructure.Reconciliation;
using Payments.Infrastructure.Retention;
using Common.Application;
using Common.Contracts;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Switching;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Payments.Infrastructure;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    /// <param name="host">
    /// Which of the service's two hosts is composing (ADR-250): the worker shares the database and none of the
    /// API's bus, consumers or outbox loops, so a second process never runs a second set of them.
    /// </param>
    public static IServiceCollection AddPaymentsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        PaymentsHost host)
    {
        // ADR-079, before any connection below is opened.
        services.AddTransportSecurity();

        // §7.1's runtime identity, no DDL; EnableRetryOnFailure makes §6.3's CreateExecutionStrategy a real retry.
        services.AddDbContext<PaymentsDbContext>(o =>
            o.UseSqlServer(
                configuration.GetConnectionString("Payments"),
                sql => sql.EnableRetryOnFailure()));

        // §9.5's inbox filter names DbContext. One instance, not AddScoped<DbContext, PaymentsDbContext>(), which
        // would commit the inbox row in a second context's own transaction.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<PaymentsDbContext>());

        // Each layer scans itself (§6.2); scanning only Application would skip this layer's command mappers.
        if (host == PaymentsHost.Api)
            services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        services.AddScoped<IUnitOfWork, EfUnitOfWork>();                     // §6.3
        services.AddScoped<IPaymentOrderStore, SqlPaymentOrderStore>();      // §3.2, §6.3
        services.AddScoped<IErasedSubjects, SqlErasedSubjects>();            // ADR-097

        // §5.6's repository registration for each aggregate.
        services.AddScoped<IPaymentIntentRepository, PaymentIntentRepository>();
        services.AddScoped<IRefundRepository, RefundRepository>();
        services.AddScoped<IPaymentNotificationLog, PaymentNotificationLog>();                 // ADR-241
        services.AddScoped<IPersonalDataErasureRepository, PersonalDataErasureRepository>();   // §11.7

        // §8.5's durable half, in EfUnitOfWork's transaction through the alias above. A missing line fails the
        // first command, not startup: ValidateOnBuild never constructs TransactionBehavior's open generic.
        services.AddScoped<IIdempotencyMarkerStore, EfIdempotencyMarkerStore>();

        // §7.5's two halves, scoped because the context is.
        services.AddScoped<IDomainEventCollector, EfDomainEventCollector>();
        services.AddScoped<IIntegrationEventPublisher, OutboxPublisher>();

        // Values, since Common.Infrastructure is every service's; one local, so no two tables name different schemas.
        const string schema = "payments";
        services.AddSingleton(new OutboxTable(schema));
        services.AddSingleton(new InboxTable(schema));
        services.AddSingleton(new IdempotencyMarkerTable(schema));

        // §9.4's, §9.5's and §8.5's retention windows, registered rather than const so the service can change them.
        services.AddSingleton(new RetentionPolicy());

        // §9.4's persisted type names; the source is separate so a test host can add its own assembly.
        // The map is lazy, so MessageTypeMapValidator is what fails the host, not the first message, on a duplicate.
        services.AddSingleton(
            new MessageTypeSource(typeof(IIntegrationEvent).Assembly, typeof(PaymentIntent).Assembly));
        services.AddSingleton(sp =>
        {
            MessageTypeSource source = sp.GetRequiredService<MessageTypeSource>();
            return new MessageTypeMap(source.Assemblies, source.Aliases, source.WrittenNames);
        });
        services.AddHostedService<MessageTypeMapValidator>();

        // §9.4's payload format. A value object on a domain event needs a converter here: a readonly record
        // struct deserialises to its default rather than failing, which §12.4's round trip catches.
        services.AddSingleton<OutboxJson>();

        // §13.3's messaging instruments.
        services.AddSingleton<MessagingMetrics>();

        // §2: no Redis, yet RetentionPurgeService resolves IIdempotencyStore for ADR-039's marker purge.
        services.AddSingleton<IIdempotencyStore, NoClaimsIdempotencyStore>();

        if (host == PaymentsHost.Api)
            services.AddApiHalf(configuration);
        else
            services.AddWorkerHalf(configuration);

        // §6.5's read side, singleton as E.2.6's sample has it, on the runtime key rather than the migrator's (§7.1).
        services.AddSingleton<IDbConnectionFactory>(
            new SqlConnectionFactory(configuration.GetConnectionString("Payments")!));

        // Readiness lives here, not in Common.Web, because it needs the connection string (§13.5).
        services
            .AddHealthChecks()
            .AddSqlServer(configuration.GetConnectionString("Payments")!, name: "sql", tags: ["ready"]);

        return services;
    }

    private static void AddWorkerHalf(this IServiceCollection services, IConfiguration configuration)
    {
        // §13.6's initialiser for this host's types, before the loops that record on them.
        services.AddHostedService<WorkerMetricsInitialiser>();

        // ADR-104's switch, which the API reads none of; with it comes ADR-115's readiness check.
        services.AddOperatorSwitches(configuration);

        // ADR-250's window over the notification log, read at start as every host's options are (§15.4).
        services
            .AddOptions<NotificationLogOptions>()
            .BindConfiguration(NotificationLogOptions.SectionName)
            .Validate(
                o => o.Retention >= NotificationLogOptions.MinimumRetention,
                $"{NotificationLogOptions.SectionName}:Retention is shorter than a day, and a channel that resends " +
                "would find its event forgotten.")
            .ValidateOnStart();

        services.AddHostedService<PaymentsRetentionService>();

        // ADR-252's loop and its pace, refused at start where a deployment states one it cannot run at.
        services
            .AddOptions<ReconciliationOptions>()
            .BindConfiguration(ReconciliationOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ReconciliationOptions>, ReconciliationOptionsValidator>();

        // ADR-260's gauge and ADR-281's, on the runtime key with the bounded connect AddApiHalf gives the outbox's.
        string metricsConnectionString = MetricsConnectionString(configuration);
        services.AddSingleton<IOverdueStats>(sp =>
            new OverdueStats(
                new SqlConnectionFactory(metricsConnectionString),
                sp.GetRequiredService<IOptions<ReconciliationOptions>>(),
                sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton<ReconciliationClaims>();
        services.AddSingleton<ReconciliationMetrics>();
        services.AddHostedService<ReconciliationWorker>();
    }

    private static void AddApiHalf(this IServiceCollection services, IConfiguration configuration)
    {
        // §13.6's outbox gauges, singletons so one meter holds one set of instruments. OutboxStats runs in gauge
        // callbacks, so it gets the runtime key (§7.1) with its own bounded connect timeout, which no query inherits.
        string metricsConnectionString = MetricsConnectionString(configuration);

        services.AddSingleton<IOutboxStats>(sp =>
            new OutboxStats(new SqlConnectionFactory(metricsConnectionString), sp.GetRequiredService<OutboxTable>()));
        services.AddSingleton(new OutboxMeter("Payments.Outbox"));
        services.AddSingleton<OutboxMetrics>();

        // Constructs the metrics singletons at start, before the bus, so they exist for the first message (§13.6).
        services.AddHostedService<MetricsInitialiser>();

        // ADR-094's report, which sends on the bus and so is the API's alone.
        services.AddScoped<IErasureReporter, ErasureReporter>();

        // The bus (§9); AddMassTransit registers its own readiness check.
        services.AddMassTransitMessaging(configuration);

        // What wakes §9.4's loop at a commit, on the context and checked at start (ADR-228).
        services.AddOutboxWake<PaymentsDbContext>();

        // §9.4's poll loop. The generic overload records the ImplementationType §12.4's fixture removes it by.
        // After the bus, since hosted services stop in reverse and the dispatcher drains into a live transport.
        services.AddHostedService<OutboxDispatcher>();

        // §9.4's, §9.5's and §8.5's retention. Last, so first stopped: an interrupted purge loses nothing.
        services.AddHostedService<RetentionPurgeService>();
    }

    private static string MetricsConnectionString(IConfiguration configuration) =>
        new SqlConnectionStringBuilder(configuration.GetConnectionString("Payments"))
        {
            ConnectTimeout = OutboxStats.ConnectTimeoutSeconds
        }.ConnectionString;
}
