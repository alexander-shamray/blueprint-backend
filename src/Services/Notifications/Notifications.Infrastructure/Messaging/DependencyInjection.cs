using System.Net.Security;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Privacy.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Transport;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Notifications.Infrastructure.Messaging;

/// <summary>§9's bus, per service because its consumers and receive endpoints are its own (§9.6).</summary>
public static class DependencyInjection
{
    /// <summary>§3.2's other events; one queue, as each writes rows here and calls nothing.</summary>
    public const string EventsQueue = "notifications-events";

    /// <summary>ADR-336's proposals and ADR-417's prices, apart from the other events (ADR-283).</summary>
    /// <remarks>A replica from before the prices skips them, so Ordering sends none until all are new (ADR-417).</remarks>
    public const string AmendmentsQueue = "notifications-amendment-events";

    /// <summary>ADR-364's reminders, on an endpoint of its own for the same reason.</summary>
    public const string RemindersQueue = "notifications-reminder-events";

    /// <summary>ADR-366's issued receipts, on an endpoint of its own for the same reason.</summary>
    public const string ReceiptsQueue = "notifications-receipt-events";

    /// <summary>§11.7's erasure request, on its own endpoint so no other consumer's failure holds it.</summary>
    public const string PrivacyQueue = "notifications-privacy";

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

        // ADR-113's switch, before the bus so the observer below can resolve it.
        services.AddOperatorSwitches(configuration);

        services.AddMassTransit(x =>
        {
            // On by default; §13.2 owns this platform's telemetry, and none of it leaves silently.
            x.DisableUsageTelemetry();

            // §3.2's Consumes column. Registering and binding are two statements and both
            // are needed; a consumer registered and never bound receives nothing.
            x.AddConsumer<IntegrationEventConsumer<OrderPlaced>>();
            x.AddConsumer<IntegrationEventConsumer<OrderConfirmed>>();
            x.AddConsumer<IntegrationEventConsumer<OrderAmendmentProposed>>();
            x.AddConsumer<IntegrationEventConsumer<OrderPriceProposed>>();
            x.AddConsumer<IntegrationEventConsumer<OrderRepriced>>();
            x.AddConsumer<IntegrationEventConsumer<OrderPacked>>();
            x.AddConsumer<IntegrationEventConsumer<OrderCancelled>>();
            x.AddConsumer<IntegrationEventConsumer<PaymentDeclined>>();
            x.AddConsumer<IntegrationEventConsumer<PaymentRefunded>>();
            x.AddConsumer<IntegrationEventConsumer<ShipmentDispatched>>();
            x.AddConsumer<IntegrationEventConsumer<ShipmentDelivered>>();
            x.AddConsumer<IntegrationEventConsumer<RegularPurchasesRunningOut>>();
            x.AddConsumer<IntegrationEventConsumer<ReceiptIssued>>();

            // §11.7's erasure request, which every holder of personal data consumes (ADR-092).
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>();
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>();

            x.UsingRabbitMq((context, cfg) =>
            {
                // First, since the switch sees only the endpoints configured after it (ADR-113). The topology bus
                // shares this one's broker, so a deferred endpoint's bindings are declared where it consumes (ADR-145).
                Uri broker = new(connectionString);
                cfg.ConnectOperatorSwitch(
                    context,
                    topology => Bus.Factory.CreateUsingRabbitMq(d =>
                    {
                        UseBroker(d, broker);
                        topology(d);
                    }));

                UseBroker(cfg, broker);

                cfg.SwitchedReceiveEndpoint(
                    context,
                    EventsQueue,
                    e =>
                    {
                        // Bare, with no redelivery: no consumer meets a wait, and none maps a command (§9.8).
                        e.UseMessageRetry(RetryPolicy.Standard);

                        // The inbox around the in-memory outbox, so its row commits after the flush (§9.8).
                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<OrderPlaced>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderConfirmed>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderPacked>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderCancelled>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PaymentDeclined>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PaymentRefunded>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<ShipmentDispatched>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<ShipmentDelivered>>(context);
                    });

                cfg.SwitchedReceiveEndpoint(
                    context,
                    AmendmentsQueue,
                    e =>
                    {
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentProposed>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderPriceProposed>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderRepriced>>(context);
                    });

                cfg.SwitchedReceiveEndpoint(
                    context,
                    RemindersQueue,
                    e =>
                    {
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<RegularPurchasesRunningOut>>(context);
                    });

                cfg.SwitchedReceiveEndpoint(
                    context,
                    ReceiptsQueue,
                    e =>
                    {
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<ReceiptIssued>>(context);
                    });

                cfg.SwitchedReceiveEndpoint(
                    context,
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

    // Both buses' broker: the host's and the operator switch's topology bus, which must not drift apart.
    private static void UseBroker(IRabbitMqBusFactoryConfigurator cfg, Uri broker) =>
        cfg.Host(
            broker,
            host =>
            {
                // MassTransit reads TLS from the port and trusts any chain, so the scheme asks (ADR-079).
                if (TransportSecurity.IsTls(broker))
                    host.UseSsl(ssl => ssl.EnforcePolicyErrors(SslPolicyErrors.RemoteCertificateChainErrors));
            });
}
