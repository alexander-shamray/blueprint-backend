using System.Net.Security;
using Common.Application;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Transport;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Web.Bff.Observability;
using Web.Bff.Persistence;
using Web.Bff.Privacy;

namespace Web.Bff.Messaging;

/// <summary>The bus: the projection's queues and erasure's; it publishes nothing and sends one completion.</summary>
public static partial class DependencyInjection
{
    /// <summary>§11.7's erasure request, on its own endpoint so no projection failure holds it.</summary>
    public const string PrivacyQueue = "bff-privacy";

    /// <summary>What the bus's consumers resolve: every handler in this host, and their instruments.</summary>
    public static IServiceCollection AddIntegrationEventHandlers(this IServiceCollection services)
    {
        // §6.2's scan, which reaches only public types, so every handler here is one.
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);

        // The inbox filter's and the consumer's instruments (§13.3), with the construction §13.6 asks of them.
        services.AddSingleton<MessagingMetrics>();
        services.AddHostedService<MetricsInitialiser>();

        return services;
    }

    public static IServiceCollection AddMassTransitMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Eager, so a host with no broker configured does not start; an empty environment variable counts as none.
        string? connectionString = configuration.GetConnectionString("RabbitMq");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:RabbitMq is not configured. The bus cannot start without it (§13.5).");
        }

        // §9.5's filter names DbContext. An alias, never a second registration, beside the filter that needs it.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<BffDbContext>());

        // §11.7's report to Privacy, sent from the consumer's scope so the endpoint's outbox holds it (ADR-094).
        services.AddScoped<IErasureReporter, ErasureReporter>();

        services.AddMassTransit(x =>
        {
            // On by default; §13.2 owns this platform's telemetry, and none of it leaves silently.
            x.DisableUsageTelemetry();

            // Registering and binding are two statements and both are needed.
            AddOrderConsumers(x);

            // §11.7's erasure request, which every holder of personal data consumes (ADR-092).
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>();
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>();

            x.UsingRabbitMq((context, cfg) =>
            {
                Uri broker = new(connectionString);
                cfg.Host(
                    broker,
                    host =>
                    {
                        // MassTransit reads TLS from the port and trusts any chain, so the scheme asks (ADR-079).
                        if (TransportSecurity.IsTls(broker))
                            host.UseSsl(ssl => ssl.EnforcePolicyErrors(SslPolicyErrors.RemoteCertificateChainErrors));
                    });

                ReceiveOrderEvents(cfg, context);

                cfg.ReceiveEndpoint(
                    PrivacyQueue,
                    e =>
                    {
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>(context);
                    });

                // No ConfigureEndpoints(context): §9.8 admits no endpoint without InboxFilter<>.
            });
        });

        // No readiness line: AddMassTransit registers "masstransit-bus", tagged ready (§13.5).
        return services;
    }

    // The projection's queues go with the orders, and erasure's stays (ADR-456).
    static partial void AddOrderConsumers(IBusRegistrationConfigurator x);

    static partial void ReceiveOrderEvents(IRabbitMqBusFactoryConfigurator cfg, IBusRegistrationContext context);
}
