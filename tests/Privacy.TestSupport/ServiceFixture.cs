using Privacy.Infrastructure.Persistence;
using Privacy.Migrator;
using Common.TestSupport;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Privacy.TestSupport;

/// <summary>Privacy's names, migrator and factory over the shared body (ADR-056).</summary>
public sealed class ServiceFixture()
    : ServiceFixture<PrivacyApiFactory, Program, PrivacyDbContext>("Privacy", redis: true)
{
    /// <summary>A host of a test's own, the fixture's but for <paramref name="configure"/> and its bus.</summary>
    /// <remarks>
    /// <see cref="MassTransitHostedService"/> does not stop a bus that is still starting, so a host disposed early
    /// would go on consuming the fixture's queue. A test sends and dispatches through <c>Factory</c> instead.
    /// </remarks>
    public WebApplicationFactory<Program> DeriveHost(Action<IWebHostBuilder> configure) =>
        Factory.WithWebHostBuilder(builder =>
        {
            configure(builder);
            builder.ConfigureTestServices(services => services.Remove(services.Single(d =>
                d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType == typeof(MassTransitHostedService))));
        });

    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Privacy",
            MigratorHost.Build,
            (services, ct) => MigratorCommand.RunAsync(services, ct),
            migratorConnectionString,
            runtimeConnectionString);

    protected override Task<int> MigrateAsync(string connectionString) => RunMigratorAsync(connectionString);

    // Real servers rather than the factory's unreachable default, because §8.5's store claims keys on one.
    protected override PrivacyApiFactory CreateFactory() =>
        new(ConnectionString, BrokerConnectionString, RedisCacheConnectionString, RedisCoordinationConnectionString);
}
