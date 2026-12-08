using Shipping.Application;
using Shipping.Infrastructure;
using Shipping.Infrastructure.Addresses;
using Shipping.Infrastructure.Carrier;
using Shipping.Infrastructure.Observability;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;
using AddressRegistration = Shipping.Infrastructure.Addresses.DependencyInjection;
using CarrierRegistration = Shipping.Infrastructure.Carrier.DependencyInjection;

namespace Shipping.Worker.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public class MetricsRegistrationTests
{
    /// <summary>Types deliberately not forced, each with the reason its instrument can go unbuilt.</summary>
    private static readonly Dictionary<Type, string> NotForced = [];

    [Fact]
    public void Every_metrics_type_is_forced_or_has_a_stated_reason_not_to_be()
    {
        // The collection, not a built provider, which cannot enumerate its registrations.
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
        registered.ShouldContain(typeof(MessagingMetrics));
        registered.ShouldContain(typeof(RequestMetrics));
        registered.ShouldContain(typeof(CarrierMetrics));
        registered.ShouldContain(typeof(AddressMetrics));
        registered.ShouldContain(typeof(ShipmentMetrics));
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

    /// <summary>All four registration helpers, over configuration that reaches nothing (§12.4).</summary>
    /// <remarks>All four, as <see cref="MetricsInitialiser"/>'s types are split across them.</remarks>
    private static ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Shipping"] =
                        "Server=shipping-sql.invalid;Database=Shipping;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@shipping-rabbit.invalid:5672",
                    // Both read eagerly by AddCarrierGateway; HTTPS because the environment below is not Development.
                    [CarrierRegistration.BaseUrlKey] = "https://shipping-carrier.invalid",
                    [CarrierRegistration.ApiKeyKey] = "not-a-real-key",
                    // Read eagerly by AddDeliveryAddressSource, which applies no https rule (§9.7).
                    [AddressRegistration.BaseUrlKey] = "http://shipping-ordering.invalid"
                })
            .Build();

        ServiceCollection services = new();
        services.AddShippingApplication();
        services.AddShippingInfrastructure(configuration);
        services.AddCarrierGateway(configuration, new TestEnvironment());
        services.AddDeliveryAddressSource(configuration);

        return services;
    }

    /// <summary>Production rather than Development, the stricter branch a registration defect is found under.</summary>
    private sealed class TestEnvironment : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Shipping.Worker.Tests";

        public string EnvironmentName { get; set; } = Environments.Production;

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
