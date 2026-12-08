using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Inventory.Application;
using Inventory.Application.Reservations;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics), typeof(InventoryMetrics)];

    /// <summary>Both registration helpers, over configuration that reaches nothing (§12.4).</summary>
    protected override ServiceCollection BuildServices()
    {
        ServiceCollection services = new();
        services.AddInventoryApplication();
        services.AddInventoryInfrastructure(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Inventory"] =
                            "Server=inventory-sql.invalid;Database=Inventory;User Id=sa;Password=not-a-real-password",
                        ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@inventory-rabbit.invalid:5672",
                        // AddRedisConnections throws without both, unreachable on the same convention.
                        ["ConnectionStrings:RedisCache"] = "inventory-redis.invalid:6379",
                        ["ConnectionStrings:RedisCoordination"] = "inventory-redis.invalid:6380"
                    })
                .Build());

        return services;
    }
}
