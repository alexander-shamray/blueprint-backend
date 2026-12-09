using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using MassTransit;
using V2 = Common.Contracts.Inventory.V2;

namespace Catalog.Infrastructure.Messaging;

/// <summary>§3.2's Consumes column for Catalog, and exactly it; Catalog-only, so the scaffold omits it.</summary>
public static class StockLevelConsumer
{
    // Public, because §9.5's inbox keys each row on the endpoint name.
    public const string Queue = "catalog-inventory-events";

    public static void AddStockLevelConsumer(this IBusRegistrationConfigurator x)
    {
        x.AddConsumer<IntegrationEventConsumer<StockLevelChanged>>();
        x.AddConsumer<IntegrationEventConsumer<V2.StockLevelChanged>>();
    }

    public static void ConfigureStockLevelEndpoint(
        this IRabbitMqBusFactoryConfigurator cfg,
        IBusRegistrationContext context) =>
        cfg.ReceiveEndpoint(
            Queue,
            e =>
            {
                e.UseMessageRetry(r =>
                {
                    // A fraction this release cannot store stays one on every attempt (§9.8, ADR-282).
                    r.Ignore<ContractMappingException>();

                    RetryPolicy.Standard(r);
                });

                // The inbox around the in-memory outbox, so its row commits after the flush (§9.8).
                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<StockLevelChanged>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<V2.StockLevelChanged>>(context);
            });
}
