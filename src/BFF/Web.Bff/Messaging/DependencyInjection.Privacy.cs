// Removed with: Privacy
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using MassTransit;
using Web.Bff.Privacy;

namespace Web.Bff.Messaging;

// §11.7's erasure: the request and the close every holder of personal data consumes (ADR-092), and the report back.
public static partial class DependencyInjection
{
    /// <summary>§11.7's erasure request, on its own endpoint so no projection failure holds it.</summary>
    public const string PrivacyQueue = "bff-privacy";

    // Sent from the consumer's scope, so the endpoint's outbox holds it (ADR-094).
    static partial void AddErasureReport(IServiceCollection services) =>
        services.AddScoped<IErasureReporter, ErasureReporter>();

    static partial void AddErasureConsumers(IBusRegistrationConfigurator x)
    {
        x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>();
        x.AddConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>();
    }

    static partial void ReceiveErasureRequests(IRabbitMqBusFactoryConfigurator cfg, IBusRegistrationContext context) =>
        cfg.ReceiveEndpoint(
            PrivacyQueue,
            e =>
            {
                e.UseMessageRetry(RetryPolicy.Standard);

                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteRequested>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<PersonalDataDeleteClosed>>(context);
            });
}
