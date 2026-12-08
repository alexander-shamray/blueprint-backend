using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shipping.Application;
using Shipping.Infrastructure;
using Shipping.Infrastructure.Addresses;
using Shipping.Infrastructure.Carrier;
using Shipping.Infrastructure.Observability;
using AddressRegistration = Shipping.Infrastructure.Addresses.DependencyInjection;
using CarrierRegistration = Shipping.Infrastructure.Carrier.DependencyInjection;

namespace Shipping.Worker.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics), typeof(CarrierMetrics), typeof(AddressMetrics), typeof(ShipmentMetrics)];

    /// <summary>All four registration helpers, over configuration that reaches nothing (§12.4).</summary>
    /// <remarks>All four, as <see cref="MetricsInitialiser"/>'s types are split across them.</remarks>
    protected override ServiceCollection BuildServices()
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
