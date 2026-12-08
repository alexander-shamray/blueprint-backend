using Inventory.Application;
using Inventory.Application.Reservations;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Observability;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public class MetricsRegistrationTests
{
    /// <summary>Types deliberately not forced, each with the reason its instrument can go unbuilt.</summary>
    private static readonly Dictionary<Type, string> NotForced = [];

    [Fact]
    public void Every_metrics_type_is_forced_or_has_a_stated_reason_not_to_be()
    {
        // The collection, not a built provider, which cannot enumerate its registrations. Both helpers run,
        // since the types are split between AddInventoryApplication and AddInventoryInfrastructure.
        Type[] registered =
        [
            .. BuildServices()
                .Select(d => d.ServiceType)
                .Where(t => t.Name.EndsWith("Metrics", StringComparison.Ordinal))
                .Distinct()
        ];

        HashSet<Type> forced =
        [
            .. typeof(MetricsInitialiser)
                .GetConstructors()
                .Single()
                .GetParameters()
                .Select(p => p.ParameterType)
        ];

        // Both directions. Unforced-and-unexplained is the drift this exists
        // for; forced-but-unregistered is a host that will not start.
        registered
            .Where(t => !forced.Contains(t) && !NotForced.ContainsKey(t))
            .ShouldBeEmpty("add it to MetricsInitialiser, or to NotForced with a reason");

        forced.ShouldBeSubsetOf(registered);
    }

    /// <summary>The gate-coverage half: the selector holds every metrics type this service registers.</summary>
    [Fact]
    public void The_metrics_selector_actually_selects_something()
    {
        Type[] registered =
        [
            .. BuildServices()
                .Select(d => d.ServiceType)
                .Where(t => t.Name.EndsWith("Metrics", StringComparison.Ordinal))
                .Distinct()
        ];

        registered.ShouldContain(typeof(OutboxMetrics));
        registered.ShouldContain(typeof(InventoryMetrics));
        registered.ShouldContain(typeof(MessagingMetrics));
        registered.ShouldContain(typeof(RequestMetrics));
    }

    [Fact]
    public void The_initialiser_is_registered_as_a_hosted_service()
    {
        // ImplementationType rather than a resolve, which would pass if another line had constructed the type.
        BuildServices()
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType)
            .ShouldContain(typeof(MetricsInitialiser));
    }

    /// <summary>Both registration helpers, over configuration that reaches nothing (§12.4).</summary>
    private static ServiceCollection BuildServices()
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
