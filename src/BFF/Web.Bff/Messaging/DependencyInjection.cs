using System.Net.Security;
using Common.Application;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Transport;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Web.Bff.Observability;
using Web.Bff.Persistence;

namespace Web.Bff.Messaging;

/// <summary>The bus, which publishes nothing. What it hears and sends is in the file of the service it goes with.
/// </summary>
public static partial class DependencyInjection
{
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

        AddErasureReport(services);

        services.AddMassTransit(x =>
        {
            // On by default; §13.2 owns this platform's telemetry, and none of it leaves silently.
            x.DisableUsageTelemetry();

            // Registering and binding are two statements and both are needed.
            AddOrderConsumers(x);
            AddErasureConsumers(x);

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
                ReceiveErasureRequests(cfg, context);

                // No ConfigureEndpoints(context): §9.8 admits no endpoint without InboxFilter<>.
            });
        });

        // No readiness line: AddMassTransit registers "masstransit-bus", tagged ready (§13.5).
        return services;
    }

    // The projection's queues go with Ordering (ADR-456) and erasure's with Privacy (ADR-457). With neither, the bus
    // starts under this host's account with no endpoint, which the next consumer needs nothing but its own file for.
    static partial void AddErasureReport(IServiceCollection services);

    static partial void AddErasureConsumers(IBusRegistrationConfigurator x);

    static partial void ReceiveErasureRequests(IRabbitMqBusFactoryConfigurator cfg, IBusRegistrationContext context);

    static partial void AddOrderConsumers(IBusRegistrationConfigurator x);

    static partial void ReceiveOrderEvents(IRabbitMqBusFactoryConfigurator cfg, IBusRegistrationContext context);
}
