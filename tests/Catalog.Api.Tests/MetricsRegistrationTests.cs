using Catalog.Application;
using Catalog.Infrastructure;
using Catalog.Infrastructure.Observability;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Catalog.Api.Tests;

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
                    ["ConnectionStrings:Catalog"] =
                        "Server=catalog-sql.invalid;Database=Catalog;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@catalog-rabbit.invalid:5672",
                    // AddRedisConnections throws without both, unreachable on the same convention.
                    ["ConnectionStrings:RedisCache"] = "catalog-redis.invalid:6379",
                    ["ConnectionStrings:RedisCoordination"] = "catalog-redis.invalid:6380"
                })
            .Build();

        ServiceCollection services = new();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(configuration);

        return services;
    }
}
