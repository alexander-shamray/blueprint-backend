using Common.Infrastructure.Outbox;
using Common.Infrastructure.Processes;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application;
using Ordering.Application.Orders;
using Ordering.Infrastructure;
using Ordering.Infrastructure.Observability;
using Ordering.Infrastructure.Pricing;
using Ordering.Infrastructure.Projections;

namespace Ordering.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
    [
        typeof(OutboxMetrics),
        typeof(OrderMetrics),
        typeof(PricingMetrics),
        typeof(PriceCopyMetrics),
        typeof(ProcessMetrics)
    ];

    /// <summary>Both halves of the service's registration, over configuration that reaches nothing (§12.4).</summary>
    protected override ServiceCollection BuildServices()
    {
        ServiceCollection services = new();
        services.AddOrderingApplication();
        services.AddOrderingInfrastructure(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Ordering"] =
                            "Server=ordering-sql.invalid;Database=Ordering;User Id=sa;Password=not-a-real-password",
                        ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@ordering-rabbit.invalid:5672",
                        // Both read eagerly by AddRedisConnections; unreachable on the same convention.
                        ["ConnectionStrings:RedisCache"] = "ordering-redis.invalid:6379",
                        ["ConnectionStrings:RedisCoordination"] = "ordering-redis.invalid:6380"
                    })
                .Build());

        return services;
    }
}
