using System.Net;
using System.Net.Http.Json;
using Inventory.Application.Stock.GetStock;
using Inventory.TestSupport;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

[Collection(nameof(IntegrationCollection))]
public sealed class StockEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private HttpClient Admin() => ReservationTestSupport.Admin(fixture);

    [Fact]
    public async Task Setting_stock_creates_the_row_and_stages_the_level()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 12 },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        StockDto? read = await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken);
        read.ShouldNotBeNull();
        read.Available.ShouldBe(12);
        read.Reserved.ShouldBe(0);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal))
            .ShouldBe(1, "§3.2's Publishes column, through §9.3's allow-list");
    }

    [Fact]
    public async Task A_weighed_count_keeps_its_fraction()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 12.5m },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken))!.Available.ShouldBe(12.5m);
    }

    [Fact]
    public async Task A_count_finer_than_a_thousandth_is_400_and_changes_nothing()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4 },
            TestContext.Current.CancellationToken);

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 12.3456m },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await put.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("OnHand");
        (await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken))!.Available.ShouldBe(4);
    }

    [Fact]
    public async Task A_stock_take_below_the_reserved_count_is_refused_with_422()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 1, committed: 4);

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 3 },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task An_empty_body_is_400_and_resets_nothing()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4 },
            TestContext.Current.CancellationToken);

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "an omitted count binds null and NotNull refuses it");
        (await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken))!.Available.ShouldBe(4);
    }

    [Fact]
    public async Task Two_first_writes_for_one_product_leave_one_row_and_no_500()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();

        HttpResponseMessage[] responses = await Task.WhenAll(
            client.PutAsJsonAsync(
                $"/v1/inventory/stock/{product}",
                new { onHand = 5 },
                TestContext.Current.CancellationToken),
            client.PutAsJsonAsync(
                $"/v1/inventory/stock/{product}",
                new { onHand = 7 },
                TestContext.Current.CancellationToken));

        responses.ShouldAllBe(
            r => r.StatusCode == HttpStatusCode.NoContent,
            "the second waited on the first's key-range lock and loaded its committed row; neither met the key");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM inventory.StockItems WHERE ProductId = {0}",
            product))
            .ShouldBe(1);
    }

    [Fact]
    public async Task An_unknown_product_reads_404_carrying_its_code()
    {
        using HttpClient client = Admin();

        HttpResponseMessage get = await client.GetAsync(
            $"/v1/inventory/stock/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        get.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");
        string body = await get.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"stock.not_found\"");
    }

    [Fact]
    public async Task Without_the_admin_permission_both_endpoints_answer_403()
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        (await client.GetAsync($"/v1/inventory/stock/{Guid.CreateVersion7()}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{Guid.CreateVersion7()}",
            new { onHand = 1 },
            TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_count_at_an_external_location_is_refused_with_422_and_lands_nowhere()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        var external = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled, StockSource)
            VALUES ({0}, N'ERP', N'Erp', 1, 0, N'External')
            """,
            external);

        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4, locationId = external },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await put.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("stock.counted_elsewhere");
        (await StockRows.OnHandAsync(fixture, product)).ShouldBe(0, "its figure is the import's (ADR-321)");
    }

    [Fact]
    public async Task With_a_second_location_a_count_names_its_location_and_lands_there()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled) VALUES ({0}, N'SECOND', N'Second', 1, 1)",
            second);

        HttpResponseMessage unplaced = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4 },
            TestContext.Current.CancellationToken);
        HttpResponseMessage unknown = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4, locationId = Guid.CreateVersion7() },
            TestContext.Current.CancellationToken);
        HttpResponseMessage placed = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand = 4, locationId = second },
            TestContext.Current.CancellationToken);

        unplaced.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await unplaced.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("stock.location_required");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        placed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.ScalarAsync<decimal>(
                "SELECT Value = OnHand FROM inventory.StockBatches WHERE ProductId = {0} AND LocationId = {1}",
                product,
                second))
            .ShouldBe(4);
        StockDto? read = await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken);
        read.ShouldNotBeNull().Available.ShouldBe(4);
    }
}
