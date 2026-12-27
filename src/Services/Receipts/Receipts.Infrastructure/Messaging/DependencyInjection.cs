using System.Net.Security;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Transport;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Receipts.Infrastructure.Messaging;

/// <summary>§9's bus, per service because its consumers and receive endpoints are its own (§9.6).</summary>
public static class DependencyInjection
{
    /// <summary>§3.2's Consumes column; one queue, as each event dispatches a command with no failure branch.</summary>
    public const string EventsQueue = "receipts-events";

    /// <summary>§11.7's erasure request, on its own endpoint so no other consumer's failure holds it.</summary>
    public const string PrivacyQueue = "receipts-privacy";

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

        services.AddMassTransit(x =>
        {
            // On by default; §13.2 owns this platform's telemetry, and none of it leaves silently.
            x.DisableUsageTelemetry();

            // §3.2's Consumes column; one registered and never bound below receives nothing.
            x.AddConsumer<IntegrationEventConsumer<OrderPacked>>();
            x.AddConsumer<IntegrationEventConsumer<OrderCancelled>>();
            x.AddConsumer<IntegrationEventConsumer<PaymentCaptured>>();
            x.AddConsumer<IntegrationEventConsumer<PaymentRefunded>>();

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

                cfg.ReceiveEndpoint(
                    EventsQueue,
                    e =>
                    {
                        // No exclusion: no mapper runs on this queue, so no ContractMappingException arises.
                        e.UseMessageRetry(RetryPolicy.Standard);

                        // The inbox around the in-memory outbox, so its row commits after the flush (§9.8).
                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<OrderPacked>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderCancelled>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PaymentCaptured>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PaymentRefunded>>(context);
                    });

                cfg.ReceiveEndpoint(
                    PrivacyQueue,
                    e =>
                    {
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>(context);
                    });

                // No ConfigureEndpoints(context): it would give a consumer a queue with neither the inbox filter
                // nor the retry policy, and §9.8 admits no endpoint without InboxFilter<>.
            });
        });

        // No readiness line: AddMassTransit registers "masstransit-bus", tagged ready (§13.5). WaitUntilStarted
        // stays false, so a broker outage fails readiness rather than boot.
        return services;
    }
}
