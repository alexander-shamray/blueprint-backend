using Exchange.Application.Connector;
using Exchange.Application.Flows;
using Exchange.Infrastructure.Import;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using Registration = Exchange.Infrastructure.Erp.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>What turns the exchange on, and what the host refuses to start on (§15.4, ADR-368).</summary>
public sealed class ExchangeSettingsTests
{
    private static readonly Dictionary<string, string?> Complete = new()
    {
        [Registration.ModeKey] = Registration.Http,
        [Registration.BaseUrlKey] = "https://erp.example.test/connector",
        [Registration.ApiKeyKey] = "not-a-real-key",
        [Registration.SellerKey] = "0199e0a0-0000-7000-8000-000000000001",
        [Registration.CatalogBaseUrlKey] = "http://catalog-api:8080",
        [Registration.InventoryBaseUrlKey] = "http://inventory-api:8080"
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(Registration.Off)]
    public void A_deployment_that_names_no_erp_calls_nobody(string? mode)
    {
        ServiceCollection services = new();

        Add(services, Environments.Production, [(Registration.ModeKey, mode)], complete: false).ShouldBeFalse();

        services.ShouldHaveSingleItem().ImplementationInstance.ShouldBe(new ExchangeSwitch(false));
    }

    [Fact]
    public void One_that_names_its_erp_reads_it()
    {
        ServiceCollection services = new();

        Add(services, Environments.Production, []).ShouldBeTrue();

        services.ShouldContain(d => d.ServiceType == typeof(IErpConnector));
        services.ShouldContain(d =>
            d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ImportWorker));
        services
            .Single(d => d.ServiceType == typeof(ExchangeSwitch))
            .ImplementationInstance.ShouldBe(new ExchangeSwitch(true));
    }

    [Theory]
    [InlineData(Registration.ModeKey, "http")]
    [InlineData(Registration.ModeKey, "On")]
    [InlineData(Registration.BaseUrlKey, null)]
    [InlineData(Registration.BaseUrlKey, "erp.example.test")]
    [InlineData(Registration.BaseUrlKey, "ftp://erp.example.test")]
    [InlineData(Registration.BaseUrlKey, "http://erp.example.test")]
    [InlineData(Registration.BaseUrlKey, "https://someone@erp.example.test")]
    [InlineData(Registration.BaseUrlKey, "https://erp.example.test/?tenant=1")]
    [InlineData(Registration.ApiKeyKey, null)]
    [InlineData(Registration.ApiKeyKey, " ")]
    [InlineData(Registration.SellerKey, null)]
    [InlineData(Registration.SellerKey, "the-shop")]
    [InlineData(Registration.SellerKey, "00000000-0000-0000-0000-000000000000")]
    [InlineData(Registration.CatalogBaseUrlKey, null)]
    [InlineData(Registration.InventoryBaseUrlKey, "inventory-api")]
    public void A_setting_that_cannot_serve_refuses_the_host_by_its_name(string key, string? value) =>
        Should.Throw<InvalidOperationException>(() => Add([], Environments.Production, [(key, value)]))
            .Message.ShouldContain(key);

    [Fact]
    public void Plain_http_to_the_erp_serves_development_alone() =>
        Should.NotThrow(
            () => Add([], Environments.Development, [(Registration.BaseUrlKey, "http://erp-simulator:8080")]));

    [Theory]
    [InlineData(nameof(ImportOptions.StockInterval), "00:00:09")]
    [InlineData(nameof(ImportOptions.ProductsInterval), "1.00:00:01")]
    [InlineData(nameof(ImportOptions.PricesInterval), "00:00:00")]
    [InlineData(nameof(ImportOptions.FullAfterOutage), "00:00:01")]
    public void An_interval_out_of_range_fails_validation(string member, string value)
    {
        ServiceCollection services = new();
        IConfiguration configuration = Configuration([($"{ImportOptions.SectionName}:{member}", value)]);
        services.AddSingleton(configuration);
        services.AddErp(configuration, Environments.Production);
        using ServiceProvider provider = services.BuildServiceProvider();

        Should.Throw<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<ImportOptions>>().Value)
            .Message.ShouldContain(member);
    }

    private static bool Add(
        ServiceCollection services,
        string environment,
        (string Key, string? Value)[] changes,
        bool complete = true) =>
        services.AddErp(Configuration(changes, complete), environment);

    private static IConfiguration Configuration((string Key, string? Value)[] changes, bool complete = true)
    {
        Dictionary<string, string?> settings = complete ? new(Complete) : [];
        foreach ((string key, string? value) in changes)
            settings[key] = value;

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
}

file static class Registrations
{
    public static bool AddErp(this ServiceCollection services, IConfiguration configuration, string environment) =>
        Registration.AddErpExchange(
            services,
            configuration,
            new HostingEnvironment { EnvironmentName = environment });
}
