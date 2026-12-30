using Privacy.TestSupport.Outbox;
using Privacy.Infrastructure.Sweep;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Redis;
using Common.TestSupport;
using Common.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Privacy.TestSupport;

/// <summary>The real Privacy host over caller-supplied dependencies (§12.4).</summary>
public class PrivacyApiFactory(
    string connectionString,
    string rabbitConnectionString,
    string? redisCacheConnectionString = null,
    string? redisCoordinationConnectionString = null)
    : WebApplicationFactory<Program>
{
    /// <summary>The authority every host must name (§11.3); <c>.invalid</c> never resolves.</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>The Redis address a host takes when a test gives none; <c>.invalid</c> never resolves.</summary>
    /// <remarks>
    /// Startup's <c>ConfigureRedisInstrumentation</c> resolves both multiplexers, so every host dials it, and
    /// <c>AbortOnConnectFail = false</c> (§8.1) is what keeps that from failing the host.
    /// </remarks>
    public const string UnreachableRedis = "redis.invalid:6379";

    /// <summary>What a request is raised with: the six holders §11.7 draws, and a service level the host
    /// accepts.</summary>
    public static IReadOnlyDictionary<string, string?> PrivacySettings { get; } = new Dictionary<string, string?>
    {
        ["Privacy:Responders:0"] = "ordering",
        ["Privacy:Responders:1"] = "payments",
        ["Privacy:Responders:2"] = "shipping",
        ["Privacy:Responders:3"] = "notifications",
        ["Privacy:Responders:4"] = "bff",
        ["Privacy:Responders:5"] = "receipts",
        ["Privacy:CompletionSlo"] = "30.00:00:00"
    };

    /// <summary>The holders of <see cref="PrivacySettings"/> in order, for a test to read rather than list again: a
    /// fork that removes a holding service has fewer (ADR-438).</summary>
    public static IReadOnlyList<string> Holders { get; } =
    [
        .. PrivacySettings
            .Where(setting => setting.Key.StartsWith("Privacy:Responders:", StringComparison.Ordinal))
            .OrderBy(setting => setting.Key, StringComparer.Ordinal)
            .Select(setting => setting.Value!)
    ];

    /// <summary>Held, so a host that refuses to start says why.</summary>
    protected override IHost CreateHost(IHostBuilder builder) => HeldStart.Create(builder);

    /// <summary>Supplies only §7.1's runtime connection; the host must not read <c>PrivacyMigrator</c>.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseSetting("ConnectionStrings:Privacy", connectionString)
            .UseSetting("ConnectionStrings:RabbitMq", rabbitConnectionString)
            .UseSetting(
                $"ConnectionStrings:{RedisConnections.Cache}",
                redisCacheConnectionString ?? UnreachableRedis)
            .UseSetting(
                $"ConnectionStrings:{RedisConnections.Coordination}",
                redisCoordinationConnectionString ?? UnreachableRedis)
            .UseSetting(AuthenticationExtensions.AuthorityKey, UnreachableAuthority)
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(PrivacySettings))
            .ConfigureServices(services =>
            {
                ConfigureAuthentication(services);

                // Only the outbox dispatcher: MassTransit's bus is a hosted service too. Left running, the dispatcher
                // drains rows underneath assertions about them; AddHostedService<T> is what sets ImplementationType.
                ServiceDescriptor hosted = services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(OutboxDispatcher));
                services.Remove(hosted);

                services.AddSingleton<OutboxDispatcher>();

                // §9.5's purge, removed by the same match, so a test that a row survives retention drives the pass.
                ServiceDescriptor purge = services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(RetentionPurgeService));
                services.Remove(purge);

                services.AddSingleton<RetentionPurgeService>();

                // ADR-092's sweep, removed by the same match, so a test that a request goes overdue drives the pass.
                ServiceDescriptor sweep = services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(OverdueSweepService));
                services.Remove(sweep);

                services.AddSingleton<OverdueSweepService>();

                // §9.4: added to rather than replaced, so a test cannot stage a type the real host would refuse.
                services
                    .Single(d => d.ServiceType == typeof(MessageTypeSource))
                    .ImplementationInstance
                    .ShouldBeSource()
                    .Add(typeof(AlwaysThrows).Assembly);

                // The projection handlers those events need; each layer scans itself (§6.2).
                services.AddPluggableFrom(typeof(AlwaysThrows).Assembly);
            });

    /// <summary>Swaps the JWT scheme for <see cref="TestAuthHandler"/> (§12.4); a host may override it.</summary>
    protected virtual void ConfigureAuthentication(IServiceCollection services)
    {
        services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
            o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
        });

        services
            .AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
    }
}

file static class ServiceDescriptorExtensions
{
    /// <summary>The registered instance as itself, with a message a failed cast would not give.</summary>
    public static MessageTypeSource ShouldBeSource(this object? instance) =>
        instance as MessageTypeSource ??
            throw new InvalidOperationException(
                "MessageTypeSource is no longer registered as a singleton instance, so the test " +
                "assembly's events cannot be added to it before the map is built (§9.4).");
}
