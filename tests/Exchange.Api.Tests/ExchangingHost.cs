using Exchange.Application;
using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Infrastructure;
using Exchange.Infrastructure.Erp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Registration = Exchange.Infrastructure.Erp.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>The exchange as the host composes it, over a real engine, a test's clock and a test's peers.</summary>
internal static class ExchangingHost
{
    public static ServiceProvider Compose(
        string connectionString,
        TimeProvider clock,
        IErpConnector connector,
        ICatalogImports catalog,
        IStockImports stock)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Exchange"] = connectionString,
                ["ConnectionStrings:RabbitMq"] = HostSmokeTests.UnreachableRabbit,
                [Registration.ModeKey] = Registration.Http,
                [Registration.BaseUrlKey] = "http://erp.invalid",
                [Registration.ApiKeyKey] = "not-a-real-key",
                [Registration.SellerKey] = Guid.CreateVersion7().ToString(),
                [Registration.CatalogBaseUrlKey] = "http://catalog.invalid",
                [Registration.InventoryBaseUrlKey] = "http://inventory.invalid"
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddExchangeApplication();
        services.AddExchangeInfrastructure(configuration);
        services.AddErpExchange(configuration, new HostingEnvironment { EnvironmentName = Environments.Development });

        // The last registration is the one resolved.
        services.AddSingleton(clock);
        services.AddSingleton(connector);
        services.AddSingleton(catalog);
        services.AddSingleton(stock);

        return services.BuildServiceProvider();
    }
}
