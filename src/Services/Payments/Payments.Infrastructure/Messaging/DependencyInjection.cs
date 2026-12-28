using System.Net.Security;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Privacy.V1;
using Common.Contracts.Shipping.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Transport;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Application.Intents;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Intents.AuthoriseSupplement;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Provider;
using Payments.Application.Refunds.RefundPayment;

namespace Payments.Infrastructure.Messaging;

/// <summary>§9's bus registration, per-service because each service's consumers and endpoints are its own.</summary>
public static class DependencyInjection
{
    /// <summary>§3.2's Consumes column; one queue, as each event dispatches a command with no failure branch.</summary>
    public const string EventsQueue = "payments-events";

    /// <summary>ADR-372's proposals, on a queue no earlier release listens on, so none skips one (ADR-283), and a
    /// re-priced order.</summary>
    public const string AmendmentsQueue = "payments-amendment-events";

    /// <summary>§11.7's erasure request, apart from <see cref="EventsQueue"/> so a provider outage never holds
    /// it.</summary>
    public const string PrivacyQueue = "payments-privacy";

    /// <summary>§3.2's Accepts column; Ordering's <c>Endpoints.PaymentsQueue</c> must name it too.</summary>
    public const string CommandsQueue = "payments-commands";

    /// <summary>In flight on each endpoint that calls the provider, each holding a connection and the order's lock
    /// for up to <see cref="Provider.ProviderHop.TotalRequestTimeout"/> (ADR-218).</summary>
    public const int ProviderEndpointConcurrency = 8;

    /// <summary>In flight on <see cref="PrivacyQueue"/>, stated so the endpoints' share of the pool is a sum
    /// (ADR-218).</summary>
    public const int PrivacyEndpointConcurrency = 4;

    /// <summary>In flight on <see cref="AmendmentsQueue"/>, whose close alone calls the provider (ADR-218).</summary>
    public const int AmendmentsEndpointConcurrency = 4;

    public static IServiceCollection AddMassTransitMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Eager, so a host with no broker, or an empty variable, fails to start rather than at bus start.
        string? connectionString = configuration.GetConnectionString("RabbitMq");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:RabbitMq is not configured. The bus cannot start without it (§13.5).");
        }

        services.AddMassTransit(x =>
        {
            // On by default, it sends usage data to a vendor; §13.2 owns this platform's telemetry.
            x.DisableUsageTelemetry();

            // §3.2's Consumes column. Registering and binding are two statements and both
            // are needed; a consumer registered and never bound receives nothing.
            x.AddConsumer<IntegrationEventConsumer<OrderPlaced>>();
            x.AddConsumer<IntegrationEventConsumer<OrderAmended>>();
            x.AddConsumer<IntegrationEventConsumer<OrderCancelled>>();

            // ADR-372: what a customer agreed to pay above what is held, and its proposal's end.
            x.AddConsumer<IntegrationEventConsumer<OrderAmendmentAccepted>>();
            x.AddConsumer<IntegrationEventConsumer<OrderAmendmentClosed>>();

            // A later attempt's amounts, which AuthorisePayment is held to (ADR-028).
            x.AddConsumer<IntegrationEventConsumer<OrderRepriced>>();

            // ADR-257: a dispatched order's payment is captured, beside the saga that finalised on the same event.
            x.AddConsumer<IntegrationEventConsumer<ShipmentDispatched>>();

            // §11.7's erasure request, which every holder of personal data consumes (ADR-092).
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>();
            x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>();

            // §3.2's Accepts column.
            x.AddConsumer<CommandConsumer<AuthorisePayment, AuthorisePaymentCommand>>();
            x.AddConsumer<CommandConsumer<EndPaymentAttempt, EndPaymentAttemptCommand>>();
            x.AddConsumer<CommandConsumer<AuthoriseSupplementaryPayment, AuthoriseSupplementCommand>>();
            x.AddConsumer<CommandConsumer<CapturePayment, CapturePaymentCommand>>();
            x.AddConsumer<CommandConsumer<RefundPayment, RefundPaymentCommand>>();

            // ADR-021's scheduler; without UseDelayedMessageScheduler below, redelivery cannot schedule.
            x.AddDelayedMessageScheduler();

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

                // ADR-021's transport half, the delayed-exchange plugin; on a broker without it redelivery hangs.
                cfg.UseDelayedMessageScheduler();

                cfg.ReceiveEndpoint(
                    EventsQueue,
                    e =>
                    {
                        // A cancellation's void or refund, an amendment's refund and a dispatch's capture call the
                        // provider, so its channel's outage holds the message back.
                        RetryProviderCalls(e, ProviderEndpointConcurrency);

                        // The inbox around the in-memory outbox, so its row commits after the flush (§9.8).
                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<OrderPlaced>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderAmended>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderCancelled>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<ShipmentDispatched>>(context);
                    });

                cfg.ReceiveEndpoint(
                    AmendmentsQueue,
                    e =>
                    {
                        RetryProviderCalls(e, AmendmentsEndpointConcurrency);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentAccepted>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentClosed>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<OrderRepriced>>(context);
                    });

                cfg.ReceiveEndpoint(
                    PrivacyQueue,
                    e =>
                    {
                        Limit(e, PrivacyEndpointConcurrency);

                        // No provider call and no channel redelivery: the erasure touches this database alone.
                        e.UseMessageRetry(RetryPolicy.Standard);

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>(context);
                        e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>(context);
                    });

                cfg.ReceiveEndpoint(
                    CommandsQueue,
                    e =>
                    {
                        Limit(e, ProviderEndpointConcurrency);

                        e.UseDelayedRedelivery(ProviderChannelRedelivery.Configure);

                        // Inside the channel's: a record that has not arrived is a wait (§3.2), so the
                        // message is released and delivered again later rather than held.
                        e.UseDelayedRedelivery(r =>
                        {
                            r.Handle<PaymentOrderNotYetKnownException>();
                            r.Intervals([.. RedeliveryLadder.Intervals]);
                        });

                        e.UseMessageRetry(r =>
                        {
                            // No immediate retry: the first two are terminal, and a wait is the redelivery's above.
                            r.Ignore<ContractMappingException>();
                            r.Ignore<PaymentMismatchException>();
                            r.Ignore<PaymentOrderNotYetKnownException>();
                            r.Ignore<UnknownPaymentChannelException>();
                            r.Ignore<PaymentChannelCircuitOpenException>();

                            RetryPolicy.Standard(r);
                        });

                        e.UseInboxAndInMemoryOutbox(context);

                        e.ConfigureConsumer<CommandConsumer<AuthorisePayment, AuthorisePaymentCommand>>(context);
                        e.ConfigureConsumer<CommandConsumer<EndPaymentAttempt, EndPaymentAttemptCommand>>(context);
                        e.ConfigureConsumer<CommandConsumer<AuthoriseSupplementaryPayment, AuthoriseSupplementCommand>>(
                            context);
                        e.ConfigureConsumer<CommandConsumer<CapturePayment, CapturePaymentCommand>>(context);
                        e.ConfigureConsumer<CommandConsumer<RefundPayment, RefundPaymentCommand>>(context);
                    });

                // No ConfigureEndpoints: it would bind an unbound consumer to a queue with no InboxFilter<>,
                // which §9.8 admits on no endpoint, so a new consumer needs a binding here as well.
            });
        });

        // AddMassTransit registers the "masstransit-bus" ready check §13.5 picks up. WaitUntilStarted stays
        // false, so a broker outage leaves a pod unready rather than unable to boot (§13.5).
        return services;
    }

    /// <summary>The limit and both retries; each endpoint types its own inbox after them (§9.8).</summary>
    private static void RetryProviderCalls(IRabbitMqReceiveEndpointConfigurator endpoint, int concurrency)
    {
        Limit(endpoint, concurrency);

        endpoint.UseDelayedRedelivery(ProviderChannelRedelivery.Configure);

        endpoint.UseMessageRetry(r =>
        {
            // A provider's 409 on the void key is terminal: the same key
            // and different figures is a defect no retry fixes (§9.8).
            r.Ignore<PaymentMismatchException>();

            // No retry restores a channel the configuration no longer names (ADR-234).
            r.Ignore<UnknownPaymentChannelException>();

            // Redelivered above, so it waits without holding a slot (ADR-247).
            r.Ignore<PaymentChannelCircuitOpenException>();

            RetryPolicy.Standard(r);
        });
    }

    /// <summary>Both halves, since MassTransit's default prefetch grows with the host's cores (ADR-218).</summary>
    private static void Limit(IRabbitMqReceiveEndpointConfigurator endpoint, int concurrency)
    {
        endpoint.PrefetchCount = concurrency;
        endpoint.ConcurrentMessageLimit = concurrency;
    }
}
