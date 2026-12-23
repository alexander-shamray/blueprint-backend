using System.Net;
using System.Text.Json;
using Exchange.Application.Neighbours;
using Exchange.Infrastructure.Neighbours;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>What Catalog and Inventory are asked, and how their answers are read (ADR-332, ADR-362).</summary>
public sealed class NeighbourClientTests
{
    private static readonly Guid Seller = Guid.Parse("0199e0a0-0000-7000-8000-000000000001");

    private static readonly Guid Product = Guid.Parse("0199e0a0-0000-7000-8000-000000000002");

    private static readonly Guid Location = Guid.Parse("0199e0a0-0000-7000-8000-000000000003");

    private const string RefusedC =
        """
        {"externalId":"C","outcome":"Refused","productId":null,"minimumRemainingShelfLifeDays":null,
        "reason":"product.barcode_taken","message":"Taken."}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_product_is_answered_in_its_place()
    {
        StubHandler stub = new(_ => (
            HttpStatusCode.OK,
            $$"""{"records":[{{Taken("A", "Created", 2)}},{{Taken("B", "Unchanged", 0)}},{{RefusedC}}]}"""));

        IReadOnlyList<ImportAnswer> answers =
            await Catalog(stub).ImportProductsAsync([Record("A"), Record("B"), Record("C")], Ct);

        answers.ShouldBe(
        [
            new ImportAnswer(true, new KnownProduct("A", Product, 2), null),
            new ImportAnswer(false, new KnownProduct("B", Product, 0), null),
            new ImportAnswer(false, null, new RefusalReason("product.barcode_taken", "Taken."))
        ]);

        (string method, string target, string? body) = stub.Asked.ShouldHaveSingleItem();
        $"{method} {target}".ShouldBe("POST /v1/catalog/imports/products");
        using JsonDocument sent = JsonDocument.Parse(body!);
        sent.RootElement.GetProperty("sellerId").GetGuid().ShouldBe(Seller);
        sent.RootElement.GetProperty("records")[0].GetRawText().ShouldBe(
            """{"externalId":"A","accountingName":"A","unit":"C62","barcodes":["1"],"forSale":true,"deleted":false}""");
    }

    [Theory]
    [InlineData("records", null, null)]
    [InlineData("records", "B", "Updated")]
    [InlineData("records", "A", "Postponed")]
    [InlineData("answers", null, null)]
    public async Task An_answer_to_something_else_fails_the_page(string member, string? externalId, string? outcome)
    {
        string body = $$"""{"{{member}}":[{{(externalId is null ? "" : Taken(externalId, outcome!, 0))}}]}""";
        HttpCatalogImports catalog = Catalog(new StubHandler(_ => (HttpStatusCode.OK, body)));

        await Should.ThrowAsync<Exception>(() => catalog.ImportPricesAsync([new PriceImport("A", 1m, "EUR")], Ct));
    }

    [Fact]
    public async Task A_product_is_found_by_the_erps_own_identifier_or_is_nobodys()
    {
        StubHandler found = new(_ => (
            HttpStatusCode.OK,
            $$"""{"productId":"{{Product}}","minimumRemainingShelfLifeDays":3}"""));

        (await Catalog(found).FindProductAsync("A/1 &", Ct)).ShouldBe(new KnownProduct("A/1 &", Product, 3));
        found.Asked.ShouldHaveSingleItem().Target.ShouldBe(
            $"/v1/catalog/imports/products?sellerId={Seller}&externalId=A%2F1%20%26");

        (await Catalog(new StubHandler(_ => (HttpStatusCode.NotFound, "{}"))).FindProductAsync("A", Ct)).ShouldBeNull();
        await Should.ThrowAsync<HttpRequestException>(
            () => Catalog(new StubHandler(_ => (HttpStatusCode.Forbidden, "{}"))).FindProductAsync("A", Ct));
    }

    [Fact]
    public async Task Only_a_location_another_system_counts_is_read_for()
    {
        StubHandler stub = new(_ => (
            HttpStatusCode.OK,
            $$"""
            [{"locationId":"{{Location}}","code":"SHOP-1","stockSource":"External","stockAsOf":null},
             {"locationId":"{{Seller}}","code":"SHOP-2","stockSource":"External","stockAsOf":"2026-12-23T12:00:00Z"},
             {"locationId":"{{Product}}","code":"WH-1","stockSource":"Own","stockAsOf":null}]
            """));

        (await new HttpStockImports(stub.Client()).GetExternalLocationsAsync(Ct)).ShouldBe(
        [
            new ExternalLocation(Location, "SHOP-1", Confirmed: false),
            new ExternalLocation(Seller, "SHOP-2", Confirmed: true)
        ]);
        stub.Asked.ShouldHaveSingleItem().Target.ShouldBe("/v1/inventory/imports/locations");
    }

    [Theory]
    [InlineData(true, true, "Snapshot")]
    [InlineData(false, false, "Changes")]
    public async Task A_page_of_figures_says_which_read_it_is_of_and_whether_it_ends_it(
        bool snapshot,
        bool last,
        string kind)
    {
        StubHandler stub = new(_ => (
            HttpStatusCode.OK,
            $$"""{"refused":[{"productId":"{{Product}}","batchCode":"B1","reason":"batch.expiry_changed"}]}"""));
        Guid read = Guid.CreateVersion7();
        DateTimeOffset asOf = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        IReadOnlyList<RefusedStock> refused = await new HttpStockImports(stub.Client()).ImportAsync(
            new StockImportPage(
                Location,
                snapshot,
                read,
                [new StockImport(Product, "B1", 1.5m, asOf, null)],
                last ? asOf : null,
                last ? [Seller] : []),
            Ct);

        refused.ShouldBe([new RefusedStock(Product, "B1", "batch.expiry_changed")]);
        (string method, string target, string? body) = stub.Asked.ShouldHaveSingleItem();
        $"{method} {target}".ShouldBe("POST /v1/inventory/imports/stock");
        using JsonDocument sent = JsonDocument.Parse(body!);
        sent.RootElement.GetProperty("kind").GetString().ShouldBe(kind);
        sent.RootElement.GetProperty("last").GetBoolean().ShouldBe(last);
        sent.RootElement.GetProperty("readId").GetGuid().ShouldBe(read);
        sent.RootElement.GetProperty("asOf").ValueKind.ShouldBe(last ? JsonValueKind.String : JsonValueKind.Null);
        sent.RootElement.GetProperty("settledOrderIds").EnumerateArray().Select(id => id.GetGuid())
            .ShouldBe(last ? [Seller] : []);
        sent.RootElement.GetProperty("records")[0].GetProperty("onHand").GetDecimal().ShouldBe(1.5m);
    }

    private static HttpCatalogImports Catalog(StubHandler stub) => new(stub.Client(), new ImportSeller(Seller));

    private static string Taken(string externalId, string outcome, int margin) =>
        $$"""
        {"externalId":"{{externalId}}","outcome":"{{outcome}}","productId":"{{Product}}",
        "minimumRemainingShelfLifeDays":{{margin}},"reason":null,"message":null}
        """;

    private static ProductImport Record(string externalId) =>
        new(externalId, externalId, "C62", ["1"], ForSale: true, Deleted: false);
}
