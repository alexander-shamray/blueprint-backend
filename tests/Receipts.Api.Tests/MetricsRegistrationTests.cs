using Receipts.Application;
using Receipts.Infrastructure;
using Receipts.Infrastructure.Observability;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics)];

    /// <summary>Both registration helpers, over configuration that reaches nothing (§12.4).</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Receipts"] =
                        "Server=receipts-sql.invalid;Database=Receipts;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@receipts-rabbit.invalid:5672",
                    // AddRedisConnections throws without both, unreachable on the same convention.
                    ["ConnectionStrings:RedisCache"] = "receipts-redis.invalid:6379",
                    ["ConnectionStrings:RedisCoordination"] = "receipts-redis.invalid:6380"
                })
            .Build();

        ServiceCollection services = new();
        services.AddReceiptsApplication();
        services.AddReceiptsInfrastructure(configuration);

        return services;
    }
}
