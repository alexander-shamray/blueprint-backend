using Catalog.Infrastructure.Messaging;
using Common.Contracts.Inventory.V1;
using Common.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using V2 = Common.Contracts.Inventory.V2;

namespace Catalog.Api.Tests;

/// <summary>§3.2's Consumes column for Catalog, as the exact set of consumer registrations.</summary>
public class StockLevelRegistrationTests
{
    [Fact]
    public void Catalog_binds_exactly_the_one_event_in_its_consumes_column_in_both_versions()
    {
        ServiceCollection services = new();

        services.AddMassTransitMessaging(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    [
                        new KeyValuePair<string, string?>(
                            "ConnectionStrings:RabbitMq",
                            "amqp://guest:guest@catalog-rabbit.invalid:5672")
                    ])
                .Build());

        services
            .Where(MessagingRegistrationTests.IsConsumerRegistration)
            .Select(d => d.ImplementationType ?? d.ServiceType)
            .Distinct()
            .ShouldBe(
                [
                    typeof(IntegrationEventConsumer<StockLevelChanged>),
                    typeof(IntegrationEventConsumer<V2.StockLevelChanged>)
                ],
                ignoreOrder: true,
                "§3.2 gives Catalog one Consumes cell, StockLevelChanged, and another event here is a " +
                "subscription the table does not give it");
    }
}
