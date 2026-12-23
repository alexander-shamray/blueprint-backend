using Exchange.Application;
using Exchange.Infrastructure;
using Exchange.Infrastructure.Observability;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Exchange.Api.Tests;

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
                    ["ConnectionStrings:Exchange"] =
                        "Server=exchange-sql.invalid;Database=Exchange;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@exchange-rabbit.invalid:5672",
                    // AddRedisConnections throws without both, unreachable on the same convention.
                    ["ConnectionStrings:RedisCache"] = "exchange-redis.invalid:6379",
                    ["ConnectionStrings:RedisCoordination"] = "exchange-redis.invalid:6380"
                })
            .Build();

        ServiceCollection services = new();
        services.AddExchangeApplication();
        services.AddExchangeInfrastructure(configuration);

        return services;
    }
}
