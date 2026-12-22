using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>The simulated ERP serves the protocol, and each course its README names (§14.1).</summary>
public sealed class SimulatorTests : IAsyncLifetime
{
    private static readonly TimeSpan SlowAnswer = TimeSpan.FromSeconds(2);

    private WebApplication _app = null!;
    private HttpClient _erp = null!;
    private OpenApiDocument _protocol = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _app = ErpSimulatorApp.Build(
            [
                "--urls=http://127.0.0.1:0",
                $"--{ErpSimulatorApp.SlowAnswerKey}={SlowAnswer}",
                "--Logging:LogLevel:Default=None"
            ],
            TimeProvider.System);
        await _app.StartAsync(Ct);

        _erp = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        _erp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "any");
        _protocol = await Protocol.DocumentAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _erp.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public void The_routes_are_the_documents()
    {
        string[] served =
        [
            .. _app.Services.GetRequiredService<EndpointDataSource>().Endpoints
                .OfType<RouteEndpoint>()
                .Select(endpoint =>
                    $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} " +
                    endpoint.RoutePattern.RawText!.Replace(":long:min(1)", "", StringComparison.Ordinal))
        ];

        served.ShouldBe(
            _protocol.Paths.SelectMany(path => path.Value.Operations!.Keys.Select(method => $"{method} {path.Key}")),
            ignoreOrder: true);
    }

    [Theory]
    [InlineData("/v1/capabilities", "Capabilities")]
    [InlineData("/v1/products", "ProductPage")]
    [InlineData("/v1/prices", "PricePage")]
    [InlineData("/v1/locations/SHOP-1/stock/snapshot", "StockPage")]
    [InlineData("/v1/locations/SHOP-2/stock/snapshot", "StockPage")]
    public async Task Each_answer_has_the_documents_shape(string path, string schema)
    {
        JsonNode page = await GetAsync(path);
        page.ShouldBeA(Schema(schema), schema);

        while (page["more"]?.GetValue<bool>() == true)
        {
            page = await GetAsync($"{path}?after={page["next"]}");
            page.ShouldBeA(Schema(schema), schema);
        }

        if (page["next"] is { } next)
            (await GetAsync($"{path.Replace("/snapshot", "", StringComparison.Ordinal)}?after={next}"))
                .ShouldBeA(Schema(schema), schema);
    }

    [Fact]
    public async Task A_full_read_has_two_pages_and_what_changes_next_is_a_page_of_its_own()
    {
        (List<JsonNode> all, string cursor, int pages) = await ReadToEndAsync("/v1/products");
        (List<JsonNode> changed, string end, _) = await ReadToEndAsync("/v1/products", cursor);
        (List<JsonNode> none, _, _) = await ReadToEndAsync("/v1/products", end);
        (List<JsonNode> again, _, _) = await ReadToEndAsync("/v1/products");

        pages.ShouldBe(2);
        Ids(all).ShouldBe(Catalogue.Products.Select(p => p.ExternalId));
        Ids(changed).ShouldBe(["SIM-MILK", "SIM-NEW"]);
        none.ShouldBeEmpty();
        Ids(again).ShouldBe([.. Ids(all).Where(id => id != "SIM-MILK"), "SIM-MILK", "SIM-NEW"]);
    }

    [Fact]
    public async Task The_catalogue_has_one_not_for_sale_one_deleted_and_two_with_one_barcode()
    {
        List<JsonNode> all = (await ReadToEndAsync("/v1/products")).Items;

        Ids(all.Where(p => p["forSale"]?.GetValue<bool>() == false)).ShouldBe(["SIM-NOT-FOR-SALE"]);
        Ids(all.Where(p => p["deleted"]!.GetValue<bool>())).ShouldBe(["SIM-DELETED"]);
        all.SelectMany(p => p["barcodes"]?.AsArray().Select(b => b!.GetValue<string>()) ?? [])
            .GroupBy(barcode => barcode)
            .Count(barcode => barcode.Count() == 2)
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_price_changes_once_the_prices_have_been_read()
    {
        (List<JsonNode> all, string cursor, _) = await ReadToEndAsync("/v1/prices");
        List<JsonNode> changed = (await ReadToEndAsync("/v1/prices", cursor)).Items;

        long before = PriceOf(all, "SIM-LAMP");
        PriceOf(changed, "SIM-LAMP").ShouldNotBe(before);

        static long PriceOf(List<JsonNode> prices, string id) =>
            prices.Single(p => p["externalId"]!.GetValue<string>() == id)["amountMinor"]!.GetValue<long>();
    }

    [Fact]
    public async Task A_snapshot_is_one_read_whatever_is_sold_between_its_pages()
    {
        const string path = "/v1/locations/SHOP-1/stock/snapshot";
        JsonNode first = await GetAsync(path);
        (await PutAsync("SHOP-1", 1, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.NoContent);
        JsonNode second = await GetAsync($"{path}?after={first["next"]}");

        first["more"]!.GetValue<bool>().ShouldBeTrue();
        second["more"]!.GetValue<bool>().ShouldBeFalse();
        foreach (string member in (string[])["readId", "documentsThrough", "asOf"])
            second[member]!.ToJsonString().ShouldBe(first[member]!.ToJsonString());

        // The sale is in the changes that go on from the snapshot's end.
        JsonNode changes = await GetAsync($"/v1/locations/SHOP-1/stock?after={second["next"]}");
        changes["documentsThrough"]!.GetValue<long>().ShouldBe(1);
        changes["readId"]!.GetValue<string>().ShouldNotBe(first["readId"]!.GetValue<string>());
        QuantityOf(changes, "SIM-LAMP", "").ShouldBe("9");
    }

    [Fact]
    public async Task One_batch_has_expired_and_one_expires_within_a_day()
    {
        List<JsonNode> stock = (await ReadToEndAsync("/v1/locations/SHOP-1/stock/snapshot")).Items;
        TimeSpan[] left =
        [
            .. stock.Where(s => s["expiry"] is not null)
                .Select(s => s["expiry"]!.GetValue<DateTimeOffset>() - DateTimeOffset.UtcNow)
                .Order()
        ];

        left.Length.ShouldBe(3);
        left[0].ShouldBeLessThan(TimeSpan.Zero);
        left[1].ShouldBeInRange(TimeSpan.Zero, TimeSpan.FromDays(1));
        left[2].ShouldBeGreaterThan(TimeSpan.FromDays(7));
    }

    [Fact]
    public async Task A_sale_is_posted_once_and_its_number_belongs_to_its_body()
    {
        (await PutAsync("SHOP-2", 4, Sale("SIM-LAMP", "2"))).ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync("SHOP-2", 4, Sale("SIM-LAMP", "2"))).ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync("SHOP-2", 4, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.Conflict);

        JsonNode stock = await GetAsync("/v1/locations/SHOP-2/stock/snapshot");
        QuantityOf(stock, "SIM-LAMP", "").ShouldBe("1");
        stock["documentsThrough"]!.GetValue<long>().ShouldBe(4);
        (await GetAsync("/v1/locations/SHOP-1/stock/snapshot"))["documentsThrough"]!.GetValue<long>().ShouldBe(0);
    }

    [Fact]
    public async Task A_sale_lowers_the_batches_it_names_and_then_the_first_to_expire()
    {
        JsonObject sale = Sale("SIM-MILK", "9", ("M-LATER", "2"));
        (await PutAsync("SHOP-1", 1, sale)).ShouldBe(HttpStatusCode.NoContent);

        List<JsonNode> stock = (await ReadToEndAsync("/v1/locations/SHOP-1/stock/snapshot")).Items;
        stock.Where(s => s["externalId"]!.GetValue<string>() == "SIM-MILK")
            .ToDictionary(s => s["batch"]!.GetValue<string>(), s => s["quantity"]!.GetValue<string>())
            .ShouldBe(new Dictionary<string, string> { ["M-SOON"] = "11", ["M-LATER"] = "22" }, ignoreOrder: true);
    }

    [Fact]
    public async Task A_batch_sold_out_is_a_change_to_zero()
    {
        string cursor = (await ReadToEndAsync("/v1/locations/SHOP-2/stock/snapshot")).Cursor;
        (await PutAsync("SHOP-2", 1, Sale("SIM-LAMP", "3"))).ShouldBe(HttpStatusCode.NoContent);

        QuantityOf(await GetAsync($"/v1/locations/SHOP-2/stock?after={cursor}"), "SIM-LAMP", "").ShouldBe("0");
    }

    [Theory]
    [InlineData("SHOP-1", "SIM-REFUSED", null, "other")]
    [InlineData("SHOP-1", "NOT-A-PRODUCT", null, "unknown-product")]
    [InlineData("SHOP-1", "SIM-MILK", "NOT-A-BATCH", "unknown-batch")]
    [InlineData("NOT-A-SHOP", "SIM-MILK", null, "unknown-location")]
    public async Task A_refused_sale_says_why_and_moves_nothing(
        string location,
        string product,
        string? batch,
        string reason)
    {
        JsonObject sale = batch is null ? Sale(product, "1") : Sale(product, "1", (batch, "1"));

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage answer = await SendAsync(location, 1, sale);
            answer.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            JsonNode refusal = (await answer.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
            refusal.ShouldBeA(Schema("Refusal"), "Refusal");
            refusal["reason"]!.GetValue<string>().ShouldBe(reason);
        }

        (await GetAsync("/v1/locations/SHOP-1/stock/snapshot"))["documentsThrough"]!.GetValue<long>().ShouldBe(0);
    }

    [Fact]
    public async Task A_refused_number_holds_nothing_back_and_one_below_an_accepted_is_out_of_order()
    {
        (await PutAsync("SHOP-1", 2, Sale("SIM-REFUSED", "1"))).ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PutAsync("SHOP-1", 3, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.NoContent);

        using HttpResponseMessage late = await SendAsync("SHOP-1", 1, Sale("SIM-LAMP", "1"));
        (await late.Content.ReadFromJsonAsync<JsonNode>(Ct))!["reason"]!.GetValue<string>().ShouldBe("out-of-order");
        (await GetAsync("/v1/locations/SHOP-1/stock/snapshot"))["documentsThrough"]!.GetValue<long>().ShouldBe(3);
    }

    [Fact]
    public async Task A_slow_sale_is_posted_before_it_is_answered_and_its_repeat_is_answered_at_once()
    {
        using var impatient = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<HttpResponseMessage> first = SendAsync("SHOP-1", 1, Sale("SIM-SLOW", "1"), impatient.Token);
        while ((await GetAsync("/v1/locations/SHOP-1/stock/snapshot"))["documentsThrough"]!.GetValue<long>() == 0)
            await Task.Delay(10, Ct);
        first.IsCompleted.ShouldBeFalse();
        await impatient.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(first);

        long asked = Stopwatch.GetTimestamp();
        (await PutAsync("SHOP-1", 1, Sale("SIM-SLOW", "1"))).ShouldBe(HttpStatusCode.NoContent);
        Stopwatch.GetElapsedTime(asked).ShouldBeLessThan(SlowAnswer);
    }

    [Fact]
    public async Task A_cancelled_sale_gives_its_goods_back_once()
    {
        (await PutAsync("SHOP-2", 1, Sale("SIM-LAMP", "2"))).ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync("SHOP-2", 1, Status("delivered"), "/status")).ShouldBe(HttpStatusCode.NoContent);
        QuantityOf(await GetAsync("/v1/locations/SHOP-2/stock/snapshot"), "SIM-LAMP", "").ShouldBe("1");

        (await PutAsync("SHOP-2", 1, Status("cancelled"), "/status")).ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync("SHOP-2", 1, Status("cancelled"), "/status")).ShouldBe(HttpStatusCode.NoContent);
        QuantityOf(await GetAsync("/v1/locations/SHOP-2/stock/snapshot"), "SIM-LAMP", "").ShouldBe("3");
    }

    [Fact]
    public async Task A_status_is_refused_for_a_number_nothing_was_posted_under()
    {
        (await PutAsync("SHOP-1", 1, Sale("SIM-REFUSED", "1"))).ShouldBe(HttpStatusCode.UnprocessableEntity);

        foreach (long number in (long[])[1, 2])
        {
            using HttpResponseMessage answer = await SendAsync("SHOP-1", number, Status("delivered"), Ct, "/status");
            JsonNode refusal = (await answer.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
            refusal.ShouldBeA(Schema("Refusal"), "Refusal");
            refusal["reason"]!.GetValue<string>().ShouldBe("unknown-document");
        }
    }

    [Theory]
    [InlineData("/v1/products?after=another.8")]
    [InlineData("/v1/prices?after=nonsense")]
    [InlineData("/v1/locations/SHOP-1/stock?after=another.7")]
    [InlineData("/v1/locations/SHOP-1/stock/snapshot?after=another.5.0199b0c47a107b429d6e3f5a7b8c9d0e")]
    public async Task A_cursor_this_process_never_gave_is_gone(string path)
    {
        using HttpResponseMessage answer = await _erp.GetAsync(path, Ct);

        answer.StatusCode.ShouldBe(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task The_location_that_is_down_is_a_503_and_the_rest_answers()
    {
        using HttpResponseMessage down = await _erp.GetAsync("/v1/locations/SIM-DOWN/stock/snapshot", Ct);

        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await PutAsync("SIM-DOWN", 1, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await PutAsync("SHOP-1", 1, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_request_with_no_key_is_refused()
    {
        using HttpClient keyless = new() { BaseAddress = _erp.BaseAddress };
        using HttpResponseMessage answer = await keyless.GetAsync("/v1/capabilities", Ct);

        answer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("many")]
    [InlineData("1.2345")]
    [InlineData("007")]
    [InlineData("-1")]
    [InlineData(null)]
    public async Task A_sale_the_simulator_cannot_read_is_a_400_and_takes_no_number(string? quantity)
    {
        JsonObject sale = Sale("SIM-LAMP", "1");
        if (quantity is null)
            sale.Remove("lines");
        else
            sale["lines"]![0]!["quantity"] = quantity;

        (await PutAsync("SHOP-1", 1, sale)).ShouldBe(HttpStatusCode.BadRequest);
        (await PutAsync("SHOP-1", 1, Sale("SIM-LAMP", "1"))).ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_null_in_a_list_of_a_sale_is_a_400(bool line)
    {
        JsonObject sale = Sale("SIM-LAMP", "1");
        if (line)
            sale["lines"] = new JsonArray((JsonNode?)null);
        else
            sale["lines"]![0]!["batches"] = new JsonArray((JsonNode?)null);

        (await PutAsync("SHOP-1", 1, sale)).ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void The_readme_names_every_product_batch_and_location_the_simulator_holds()
    {
        string readme = File.ReadAllText(
            Path.Combine(Protocol.RepositoryRoot(), "deploy", "compose", "erp-simulator", "README.md"));

        IEnumerable<string> held = Catalogue.Products
            .Concat(Catalogue.ChangedProducts)
            .Select(p => p.ExternalId)
            .Concat(Catalogue.Stock.Keys)
            .Concat(Catalogue.Stock.Values.SelectMany(stock => stock).Select(b => b.Code).Where(code => code != ""))
            .Append(Catalogue.Down);
        foreach (string name in held)
            readme.ShouldContain($"`{name}`");
    }

    private IOpenApiSchema Schema(string name) => _protocol.Components!.Schemas![name];

    private async Task<JsonNode> GetAsync(string path) => (await _erp.GetFromJsonAsync<JsonNode>(path, Ct))!;

    private async Task<(List<JsonNode> Items, string Cursor, int Pages)> ReadToEndAsync(
        string path,
        string? after = null)
    {
        List<JsonNode> items = [];
        for (int pages = 1; ; pages++)
        {
            JsonNode page = await GetAsync(after is null ? path : $"{path}?after={after}");
            items.AddRange(page["items"]!.AsArray().Select(item => item!));
            after = page["next"]!.GetValue<string>();
            if (!page["more"]!.GetValue<bool>())
                return (items, after, pages);
        }
    }

    private async Task<HttpStatusCode> PutAsync(string location, long number, JsonObject body, string below = "")
    {
        using HttpResponseMessage answer = await SendAsync(location, number, body, Ct, below);

        return answer.StatusCode;
    }

    private Task<HttpResponseMessage> SendAsync(string location, long number, JsonObject body) =>
        SendAsync(location, number, body, Ct);

    private Task<HttpResponseMessage> SendAsync(
        string location,
        long number,
        JsonObject body,
        CancellationToken ct,
        string below = "") =>
        _erp.PutAsJsonAsync($"/v1/locations/{location}/documents/{number}{below}", body, ct);

    private JsonObject Sale(string product, string quantity, params (string Code, string Quantity)[] batches)
    {
        JsonObject sale = new()
        {
            ["orderId"] = "0199b0c4-1d2e-7a3b-8c4d-5e6f7a8b9c0d",
            ["packedAt"] = "2027-01-15T09:30:00+00:00",
            ["currency"] = "EUR",
            ["pricesIncludeTax"] = true,
            ["totalMinor"] = 1500,
            ["lines"] = new JsonArray(new JsonObject
            {
                ["externalId"] = product,
                ["quantity"] = quantity,
                ["unit"] = "C62",
                ["unitPriceMinor"] = 1000,
                ["amountMinor"] = 1000,
                ["discountMinor"] = 0,
                ["taxCategory"] = "standard",
                ["taxRate"] = 0.2,
                ["taxMinor"] = 167,
                ["batches"] = new JsonArray(
                [
                    .. batches.Select(b => new JsonObject { ["batch"] = b.Code, ["quantity"] = b.Quantity })
                ])
            }),
            ["charges"] = new JsonArray(new JsonObject
            {
                ["kind"] = "delivery",
                ["amountMinor"] = 500,
                ["discountMinor"] = 0,
                ["taxCategory"] = null,
                ["taxRate"] = null,
                ["taxMinor"] = null
            })
        };

        // So that what these tests send is what a caller of the protocol would.
        sale.ShouldBeA(Schema("Document"), "Document");

        return sale;
    }

    private JsonObject Status(string status)
    {
        JsonObject body = new() { ["status"] = status, ["occurredAt"] = "2027-01-16T12:00:00+00:00" };
        body.ShouldBeA(Schema("Status"), "Status");

        return body;
    }

    private static string[] Ids(IEnumerable<JsonNode> items) =>
        [.. items.Select(item => item["externalId"]!.GetValue<string>())];

    private static string QuantityOf(JsonNode page, string product, string batch) =>
        page["items"]!.AsArray()
            .Single(item => item!["externalId"]!.GetValue<string>() == product &&
                item["batch"]!.GetValue<string>() == batch)!["quantity"]!.GetValue<string>();
}
