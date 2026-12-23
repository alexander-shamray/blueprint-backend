using Common.Infrastructure.Messaging;
using Common.Infrastructure.Redis;
using Microsoft.Extensions.DependencyInjection;
using Exchange.TestSupport;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>Exchange reaches neither Redis: no command here claims a §8.5 key, and nothing is cached.</summary>
public sealed class NoRedisTests
{
    [Fact]
    public void The_host_starts_with_no_redis_key_and_registers_no_connection()
    {
        using ExchangeApiFactory factory = new(
            "Server=sql.invalid;Database=Exchange;User Id=x;Password=x;TrustServerCertificate=true",
            "amqp://exchange-svc:x@rabbit.invalid:5672");

        IServiceProvider services = factory.Services;

        // By name, not by a package reference: a test proving the service has no
        // Redis should not be the thing that gives its project one. The type is
        // still loadable, because Common.Infrastructure carries the package.
        Type multiplexer = Type.GetType("StackExchange.Redis.IConnectionMultiplexer, StackExchange.Redis") ??
            throw new InvalidOperationException(
                "StackExchange.Redis did not load; the assertions below would prove nothing.");
        IKeyedServiceProvider keyed = (IKeyedServiceProvider)services;

        services.GetService(multiplexer).ShouldBeNull();
        keyed.GetKeyedService(multiplexer, RedisConnections.Cache).ShouldBeNull();
        keyed.GetKeyedService(multiplexer, RedisConnections.Coordination).ShouldBeNull();

        // RetentionPurgeService resolves IIdempotencyStore for ADR-039's purge, which this proves works without Redis.
        services.GetRequiredService<RetentionPurgeService>().ShouldNotBeNull();
    }
}
