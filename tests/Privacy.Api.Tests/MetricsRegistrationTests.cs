using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Privacy.Application;
using Privacy.Infrastructure;
using Privacy.Infrastructure.Observability;
using Privacy.TestSupport;

namespace Privacy.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics), typeof(ErasureMetrics)];

    /// <summary>Both registration helpers, over configuration that reaches nothing (§12.4).</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Privacy"] =
                        "Server=privacy-sql.invalid;Database=Privacy;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@privacy-rabbit.invalid:5672",
                    // AddRedisConnections throws without both, unreachable on the same convention.
                    ["ConnectionStrings:RedisCache"] = "privacy-redis.invalid:6379",
                    ["ConnectionStrings:RedisCoordination"] = "privacy-redis.invalid:6380"
                })
            .AddInMemoryCollection(PrivacyApiFactory.PrivacySettings)
            .Build();

        ServiceCollection services = new();
        services.AddPrivacyApplication();
        services.AddPrivacyInfrastructure(configuration);

        return services;
    }
}
