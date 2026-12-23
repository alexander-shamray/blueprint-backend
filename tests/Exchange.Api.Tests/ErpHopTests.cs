using System.Net;
using Exchange.Application.Connector;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Erp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Shouldly;
using Xunit;
using Registration = Exchange.Infrastructure.Erp.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>The connector's client as the host builds it: whose failures stop whose calls (ADR-370).</summary>
public sealed class ErpHopTests
{
    [Fact]
    public async Task A_location_whose_calls_fail_opens_no_circuit_for_another_or_for_the_catalogue()
    {
        StubHandler stub = new(request =>
            request.RequestUri!.AbsolutePath.Contains("/SHOP-1/", StringComparison.Ordinal)
                ? (HttpStatusCode.ServiceUnavailable, "")
                : (HttpStatusCode.NoContent, ""));
        using ServiceProvider host = Compose(stub);
        IErpConnector connector = host.GetRequiredService<IErpConnector>();

        for (int call = 0; call < ErpHop.CircuitBreakerMinimumThroughput; call++)
            await Should.ThrowAsync<ConnectorFaultException>(() => PutAsync(connector, "SHOP-1"));

        stub.Asked.Count.ShouldBeLessThan(
            ErpHop.CircuitBreakerMinimumThroughput * (ErpHop.MaxRetryAttempts + 1),
            "the failing location's own circuit opened, so the other's is what the next call shows");
        (await PutAsync(connector, "SHOP-2")).ShouldBeNull();
    }

    [Fact]
    public async Task A_catalogue_that_fails_holds_back_no_sale()
    {
        StubHandler stub = new(request => request.RequestUri!.AbsolutePath switch
        {
            "/v1/products" => (HttpStatusCode.ServiceUnavailable, ""),
            "/v1/capabilities" =>
                (HttpStatusCode.OK, """{"products":true,"prices":true,"stock":true,"documents":true}"""),
            _ => (HttpStatusCode.NoContent, "")
        });
        using ServiceProvider host = Compose(stub);
        IErpConnector connector = host.GetRequiredService<IErpConnector>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        for (int call = 0; call < ErpHop.CircuitBreakerMinimumThroughput; call++)
            await Should.ThrowAsync<ConnectorFaultException>(() => connector.ReadProductsAsync(null, ct));

        (await connector.GetCapabilitiesAsync(ct)).Documents.ShouldBeTrue();
        (await PutAsync(connector, "SHOP-1")).ShouldBeNull();
    }

    [Theory]
    [InlineData("http://erp.invalid/v1/products?limit=200", "/products")]
    [InlineData("http://erp.invalid/a/v1/capabilities", "/capabilities")]
    [InlineData("http://erp.invalid/v1/locations/SHOP-1/stock?after=a", "SHOP-1")]
    [InlineData("http://erp.invalid/a/v1/locations/SHOP%201%2FA/documents/7/status", "SHOP%201%2FA")]
    public void A_circuit_is_a_locations_or_a_routes(string address, string circuit) =>
        ErpHop.CircuitOf(new Uri(address)).ShouldBe(circuit);

    private static Task<SaleRefusal?> PutAsync(IErpConnector connector, string code) =>
        connector.PutStatusAsync(
            code,
            1,
            SaleStatus.Delivered,
            FakeErp.AsOf,
            TestContext.Current.CancellationToken);

    private static ServiceProvider Compose(StubHandler stub)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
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
        services.AddErpExchange(configuration, new HostingEnvironment { EnvironmentName = Environments.Development });

        // The last primary handler configured is the one built.
        services.AddHttpClient(ErpHop.ClientName).ConfigurePrimaryHttpMessageHandler(() => stub);

        return services.BuildServiceProvider();
    }
}
