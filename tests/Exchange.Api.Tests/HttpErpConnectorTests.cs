using System.Net;
using ErpSimulator;
using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Infrastructure.Erp;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>The adapter against the protocol's simulator, and against answers no connector should give (ADR-367).
/// </summary>
public sealed class HttpErpConnectorTests
{
    private const string Page = """{"items":[ITEMS],"next":"c1","more":false}""";

    private const string StockPage =
        """
        {"items":[ITEMS],"next":"c1","more":false,"readId":"0199e0a0-0000-7000-8000-000000000001",
        "documentsThrough":0,"asOf":"2026-12-23T12:00:00+05:00"}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_simulated_erp_is_read_to_the_end_of_each_flow()
    {
        await using SimulatedErp erp = await SimulatedErp.StartAsync();
        HttpErpConnector connector = new(erp.Client());

        (await connector.GetCapabilitiesAsync(Ct)).ShouldBe(new ErpCapabilities(true, true, true));

        ErpPage<ErpProduct> first = (await connector.ReadProductsAsync(null, Ct)).ShouldNotBeNull();
        first.More.ShouldBeTrue();
        first.Items.Count.ShouldBe(ErpSimulatorApp.PageLimit);
        first.Items[0].Record.ShouldNotBeNull().AccountingName.ShouldBe("LAMP DESK WALNUT 40W");
        first.Items.Single(item => item.ExternalId == "SIM-DELETED").Record.ShouldNotBeNull().Deleted.ShouldBeTrue();

        ErpPage<ErpProduct> last = (await connector.ReadProductsAsync(first.Next, Ct)).ShouldNotBeNull();
        last.More.ShouldBeFalse();

        ErpPage<ErpPrice> prices = (await connector.ReadPricesAsync(null, Ct)).ShouldNotBeNull();
        prices.Items[0].Record.ShouldBe(new ErpPrice("SIM-LAMP", 5490, "EUR"));

        ErpStockPage stock = (await connector.ReadStockAsync("SHOP-2", null, snapshot: true, Ct)).ShouldNotBeNull();
        stock.More.ShouldBeFalse();
        stock.Items.Select(item => (item.ExternalId, item.Record!.Batch, item.Record.Quantity))
            .ShouldBe([("SIM-LAMP", "", 3m), ("SIM-MILK", "M-LATER", 8m)]);
        stock.Items[1].Record!.Expiry.ShouldNotBeNull().Offset.ShouldBe(TimeSpan.Zero);

        ErpStockPage changes =
            (await connector.ReadStockAsync("SHOP-2", stock.Next, snapshot: false, Ct)).ShouldNotBeNull();
        changes.ReadId.ShouldNotBe(stock.ReadId);
    }

    [Fact]
    public async Task A_cursor_the_connector_does_not_hold_is_no_page()
    {
        await using SimulatedErp erp = await SimulatedErp.StartAsync();
        HttpErpConnector connector = new(erp.Client());

        (await connector.ReadProductsAsync("another.1", Ct)).ShouldBeNull();
        (await connector.ReadStockAsync("SHOP-1", "another.1", snapshot: false, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("SIM-DOWN")]
    [InlineData("NO-SUCH-SHOP")]
    [InlineData("..")]
    public async Task A_location_that_cannot_be_read_is_a_fault(string code)
    {
        await using SimulatedErp erp = await SimulatedErp.StartAsync();
        HttpErpConnector connector = new(erp.Client());

        await Should.ThrowAsync<ConnectorFaultException>(
            () => connector.ReadStockAsync(code, null, snapshot: true, Ct));
    }

    [Fact]
    public async Task What_is_asked_is_the_documents_route_under_the_configured_path()
    {
        StubHandler stub = new(_ => (HttpStatusCode.OK, StockPage.Replace("ITEMS", "", StringComparison.Ordinal)));
        HttpErpConnector connector = new(stub.Client("http://erp.invalid/connector/"));

        await connector.ReadStockAsync("SHOP 1/A", "a+b", snapshot: false, Ct);

        stub.Asked.ShouldHaveSingleItem().Target.ShouldBe(
            $"/connector/v1/locations/SHOP%201%2FA/stock?limit={IStockImports.PageSize}&after=a%2Bb");
    }

    [Theory]
    [InlineData(""" "accountingName":null,"forSale":true """)]
    [InlineData(""" "forSale":true """)]
    [InlineData(""" "accountingName":"A","forSale":"yes" """)]
    public async Task A_product_the_protocol_does_not_have_is_named_and_the_rest_of_its_page_read(string members)
    {
        string product = $$"""{"externalId":"A","unit":"C62","barcodes":[],"deleted":false,{{members}}}""";
        const string good =
            """{"externalId":"B","accountingName":"B","unit":"C62","barcodes":[],"forSale":true,"deleted":false}""";
        HttpErpConnector connector = Answering(Page, $"{product},{good}");

        ErpPage<ErpProduct> page = (await connector.ReadProductsAsync(null, Ct)).ShouldNotBeNull();

        page.Items[0].ShouldBe(new ErpRecord<ErpProduct>("A", null));
        page.Items[1].Record.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("""{"externalId":"A","batch":"B1","quantity":1.5,"expiry":null}""", "A", "B1")]
    [InlineData("""{"externalId":"A","batch":"B1","quantity":"-1","expiry":null}""", "A", "B1")]
    [InlineData("""{"externalId":"A","batch":"B1","quantity":"1.2345","expiry":null}""", "A", "B1")]
    [InlineData("""{"externalId":"A","batch":"B1","quantity":"1","expiry":"2026-12-23T12:00:00"}""", "A", "B1")]
    [InlineData("""{"externalId":"A","batch":"B1","quantity":"1"}""", "A", "B1")]
    [InlineData("""{"externalId":7,"batch":"B1","quantity":"1","expiry":null}""", null, "B1")]
    [InlineData("""{"externalId":"A","batch":1,"quantity":"1","expiry":null}""", "A", null)]
    [InlineData("""{"externalId":"\ud800","batch":"B1","quantity":"1","expiry":null}""", null, "B1")]
    [InlineData("""{"externalId":"A","batch":"\ud800","quantity":"1","expiry":null}""", "A", null)]
    [InlineData("""{"externalId":"A","\ud800":1,"quantity":"1","expiry":null}""", "A", null)]
    [InlineData("null", null, null)]
    [InlineData("[]", null, null)]
    public async Task A_figure_the_protocol_does_not_have_is_no_record(
        string figure,
        string? externalId,
        string? batch)
    {
        ErpStockPage page =
            (await Answering(StockPage, figure).ReadStockAsync("SHOP-1", null, snapshot: true, Ct)).ShouldNotBeNull();

        page.Items.ShouldHaveSingleItem().ShouldBe(new ErpRecord<ErpStock>(externalId, null, batch));
        page.AsOf.ShouldBe(new DateTimeOffset(2026, 12, 23, 7, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.Redirect, "{}")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.OK, "null")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, """{"items":[],"more":false}""")]
    [InlineData(HttpStatusCode.OK, """{"items":[],"next":"","more":false}""")]
    public async Task An_answer_that_is_no_page_is_a_fault(HttpStatusCode status, string body)
    {
        HttpErpConnector connector = new(new StubHandler(_ => (status, body)).Client());

        await Should.ThrowAsync<ConnectorFaultException>(() => connector.ReadPricesAsync(null, Ct));
    }

    [Fact]
    public async Task A_page_longer_than_was_asked_for_is_a_fault()
    {
        string items = string.Join(
            ',',
            Enumerable.Repeat("""{"externalId":"A","amountMinor":1,"currency":"EUR"}""", ICatalogImports.PageSize + 1));

        await Should.ThrowAsync<ConnectorFaultException>(() => Answering(Page, items).ReadPricesAsync(null, Ct));
    }

    [Fact]
    public async Task A_page_of_stock_with_no_offset_on_its_moment_is_a_fault()
    {
        string body = StockPage
            .Replace("ITEMS", "", StringComparison.Ordinal)
            .Replace("+05:00", "", StringComparison.Ordinal);
        HttpErpConnector connector = new(new StubHandler(_ => (HttpStatusCode.OK, body)).Client());

        await Should.ThrowAsync<ConnectorFaultException>(
            () => connector.ReadStockAsync("SHOP-1", null, snapshot: true, Ct));
    }

    private static HttpErpConnector Answering(string page, string items) =>
        new(new StubHandler(_ => (HttpStatusCode.OK, page.Replace("ITEMS", items, StringComparison.Ordinal))).Client());
}
