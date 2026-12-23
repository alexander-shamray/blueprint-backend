using System.Globalization;
using Catalog.TestSupport;
using Common.Application;
using Common.Infrastructure.Identity;
using Common.TestSupport;
using ErpSimulator;
using Exchange.Application.Sales.RecordOrderPacked;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.Infrastructure.Neighbours;
using Exchange.TestSupport;
using Inventory.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.IntegrationTests.Journey;
using Shouldly;
using Xunit;
using CatalogFixture = Catalog.TestSupport.ServiceFixture;
using ExchangeFixture = Exchange.TestSupport.ServiceFixture;
using ExchangeRegistration = Exchange.Infrastructure.Erp.DependencyInjection;
using InventoryFixture = Inventory.TestSupport.ServiceFixture;

namespace Platform.IntegrationTests;

/// <summary>The simulated ERP's records through Exchange's own host into Catalog's and Inventory's, each side running
/// its real contract, and a sale back to the ERP (ADR-332, ADR-362, ADR-368, ADR-370).</summary>
/// <remarks>No broker and no Redis: an import claims no key (§8.5), and what it announces is each owner's own suite's.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class ErpExchangeTests : IAsyncLifetime
{
    private const string UnreachableBroker = "amqp://guest:guest@rabbit.invalid:5672";

    private static readonly Guid Seller = Guid.CreateVersion7();

    private readonly SqlServerContainer _sql = new();

    private readonly WebApplication _erp = ErpSimulatorApp.Build(
        ["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=None"],
        TimeProvider.System);

    private CatalogApiFactory _catalog = null!;
    private InventoryApiFactory _inventory = null!;
    private ExchangingFactory _exchange = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sql.StartAsync(Ct), _erp.StartAsync(Ct));
        int[] exits = await Task.WhenAll(
            CatalogFixture.RunMigratorAsync(Connection("Catalog")),
            InventoryFixture.RunMigratorAsync(Connection("Inventory")),
            ExchangeFixture.RunMigratorAsync(Connection("Exchange")));
        exits.ShouldAllBe(exit => exit == 0);

        _catalog = new CatalogApiFactory(Connection("Catalog"), UnreachableBroker);
        _inventory = new InventoryApiFactory(Connection("Inventory"), UnreachableBroker);
        _exchange = new ExchangingFactory(
            Connection("Exchange"),
            _erp.Urls.First(),
            _catalog.Server,
            _inventory.Server);
    }

    public async ValueTask DisposeAsync()
    {
        _exchange?.Dispose();
        _inventory?.Dispose();
        _catalog?.Dispose();
        await _erp.DisposeAsync();
        await _sql.DisposeAsync();
    }

    [Fact]
    public async Task An_erps_records_become_drafts_and_batches_and_what_an_owner_refuses_is_kept_for_a_person()
    {
        await HandShopOverAsync();
        await RunAsync();

        // Everything but the product deleted before it was known and the one whose barcode is another's.
        (await ScalarAsync<int>("Catalog", "SELECT COUNT(*) FROM catalog.Products WHERE ExternalId IS NOT NULL"))
            .ShouldBe(6);
        (await ScalarAsync<decimal>(
            "Catalog",
            "SELECT PriceAmount FROM catalog.Products WHERE ExternalId = 'SIM-LAMP'")).ShouldBe(54.90m);
        (await RefusalsAsync()).ShouldBe(
            ["prices SIM-SAME-BARCODE", "products SIM-SAME-BARCODE"],
            ignoreOrder: true);

        (await ScalarAsync<int>("Inventory", "SELECT COUNT(*) FROM inventory.StockBatches WHERE OnHand > 0"))
            .ShouldBe(7);
        (await ScalarAsync<int>("Inventory", "SELECT COUNT(*) FROM inventory.Locations WHERE StockAsOf IS NOT NULL"))
            .ShouldBe(1);

        // Read again whole, everything stands as it was: the convergence both imports promise their one caller.
        await ExecuteAsync("Exchange", "UPDATE exchange.ImportFlows SET FullRequestedAt = SYSDATETIMEOFFSET()");
        await RunAsync();

        (await ScalarAsync<int>("Exchange", "SELECT COUNT(*) FROM exchange.ImportFlows WHERE FailingSince IS NULL"))
            .ShouldBe(3);
        (await RefusalsAsync()).Count.ShouldBe(2);
        (await ScalarAsync<int>("Inventory", "SELECT COUNT(*) FROM inventory.StockBatches WHERE OnHand > 0"))
            .ShouldBe(7);
    }

    [Fact]
    public async Task A_sale_the_erp_has_counted_leaves_the_shelf_and_the_orders_commitment_together()
    {
        await HandShopOverAsync();
        await RunAsync();
        Guid shop = await ScalarAsync<Guid>("Inventory", "SELECT Id FROM inventory.Locations WHERE Code = 'SHOP-1'");
        Guid lamp = await ScalarAsync<Guid>("Catalog", "SELECT Id FROM catalog.Products WHERE ExternalId = 'SIM-LAMP'");
        Guid order = Guid.CreateVersion7();
        await ExecuteAsync(
            "Inventory",
            $"""
            INSERT INTO inventory.Reservations (OrderId, Status, UnavailableProductIds, CreatedAt, UpdatedAt)
            VALUES ('{order}', 'Fulfilled', '[]', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());

            INSERT INTO inventory.ReservationLines (OrderId, ProductId, Quantity, LocationId)
            VALUES ('{order}', '{lamp}', 2, '{shop}');

            UPDATE inventory.LocationStocks
            SET Committed = 2
            WHERE LocationId = '{shop}'
                AND ProductId = '{lamp}';
            """);

        PackedLine line = new(lamp, shop, "C62", 2m, 54.90m, 0m, null, []);
        await using (AsyncServiceScope scope = _exchange.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new RecordOrderPackedCommand(
                    new OrderId(order),
                    new PackedSale(DateTimeOffset.UtcNow, "EUR", true, [line], [])),
                Ct);
        }

        ExportCycle cycle = _exchange.Services.GetRequiredService<ExportCycle>();
        while (await cycle.RunAsync(Ct))
        {
        }

        (await ScalarAsync<string>("Exchange", "SELECT State FROM exchange.SaleDocuments")).ShouldBe("Accepted");
        (await SettledAsync()).ShouldBe(0, "no figure counts it yet");

        await ExecuteAsync("Exchange", "UPDATE exchange.ImportFlows SET FullRequestedAt = SYSDATETIMEOFFSET()");
        await RunAsync();

        (await SettledAsync()).ShouldBe(1);
        (await ScalarAsync<decimal>(
            "Inventory",
            $"SELECT SUM(OnHand) FROM inventory.StockBatches WHERE ProductId = '{lamp}'")).ShouldBe(8m);
        (await ScalarAsync<decimal>(
            "Inventory",
            $"SELECT Committed FROM inventory.LocationStocks WHERE ProductId = '{lamp}'")).ShouldBe(0m);
    }

    private Task<int> SettledAsync() =>
        ScalarAsync<int>("Inventory", "SELECT COUNT(*) FROM inventory.ReservationLines WHERE Settled = 1");

    private Task HandShopOverAsync() =>
        ExecuteAsync(
            "Inventory",
            "UPDATE TOP (1) inventory.Locations SET Code = 'SHOP-1', StockSource = 'External', StockAsOf = NULL");

    private async Task RunAsync() =>
        await _exchange.Services.GetRequiredService<ImportWorker>().RunOnceAsync(Ct);

    private async Task<IReadOnlyList<string>> RefusalsAsync()
    {
        List<string> refusals = [];
        await using SqlConnection connection = await OpenAsync("Exchange");
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Flow, Subject FROM exchange.Refusals";
        await using SqlDataReader reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            refusals.Add($"{reader.GetString(0)} {reader.GetString(1)}");

        return refusals;
    }

    private async Task<T> ScalarAsync<T>(string service, string sql)
    {
        await using SqlConnection connection = await OpenAsync(service);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;

        return (T)Convert.ChangeType(
            (await command.ExecuteScalarAsync(Ct)).ShouldNotBeNull(),
            typeof(T),
            CultureInfo.InvariantCulture);
    }

    private async Task ExecuteAsync(string service, string sql)
    {
        await using SqlConnection connection = await OpenAsync(service);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<SqlConnection> OpenAsync(string service)
    {
        SqlConnection connection = new(Connection(service));
        await connection.OpenAsync(Ct);

        return connection;
    }

    private string Connection(string service) =>
        new SqlConnectionStringBuilder(_sql.GetConnectionString()) { InitialCatalog = service }.ConnectionString;

    /// <summary>Exchange with the simulated ERP named, its neighbours served in memory and its workers driven by hand.
    /// </summary>
    private sealed class ExchangingFactory(string sql, string erp, TestServer catalog, TestServer inventory)
        : ExchangeApiFactory(sql, UnreachableBroker)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder
                .UseEnvironment(Environments.Development)
                .UseSetting(ExchangeRegistration.ModeKey, ExchangeRegistration.Http)
                .UseSetting(ExchangeRegistration.BaseUrlKey, erp)
                .UseSetting(ExchangeRegistration.ApiKeyKey, "not-a-real-key")
                .UseSetting(ExchangeRegistration.SellerKey, Seller.ToString())
                .UseSetting(ExchangeRegistration.CatalogBaseUrlKey, "http://catalog.invalid")
                .UseSetting(ExchangeRegistration.InventoryBaseUrlKey, "http://inventory.invalid")
                .UseSetting("Identity:Client:ClientId", "exchange-api")
                .UseSetting("Identity:Client:ClientSecret", "not-a-real-secret")
                .UseSetting("Identity:Client:Scope", "commerce-api")
                .ConfigureTestServices(services =>
                {
                    Type[] workers = [typeof(ImportWorker), typeof(ExportWorker)];
                    foreach (Type worker in workers)
                    {
                        services.Remove(services.Single(d =>
                            d.ServiceType == typeof(IHostedService) && d.ImplementationType == worker));
                    }

                    services.AddSingleton<ImportWorker>();

                    // The realm's own suite proves the grant; here each peer is told what the client would hold.
                    services.AddSingleton<ITokenCache, StandInTokens>();
                    services.AddHttpClient(NeighbourHop.CatalogClient)
                        .ConfigurePrimaryHttpMessageHandler(() => new GrantedHandler(catalog, "catalog:import"));
                    services.AddHttpClient(NeighbourHop.InventoryClient)
                        .ConfigurePrimaryHttpMessageHandler(() => new GrantedHandler(inventory, "inventory:import"));
                });
        }
    }

    private sealed class StandInTokens : ITokenCache
    {
        public Task<string> GetAsync(string scope, CancellationToken ct) => Task.FromResult("stand-in");

        public void Evict(string scope, string token)
        {
        }
    }

    private sealed class GrantedHandler(TestServer peer, string permission) : DelegatingHandler(peer.CreateHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.Headers.Add("X-Test-User", Seller.ToString());
            request.Headers.Add("X-Test-Permissions", permission);

            return base.SendAsync(request, ct);
        }
    }
}
