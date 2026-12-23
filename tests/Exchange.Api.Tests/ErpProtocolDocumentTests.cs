using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Erp;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>The ERP protocol's document holds the figures Exchange calls with, and the limits it is built on (ADR-367).
/// </summary>
/// <remarks>It is read by someone without this source. Its bodies are held to the simulator's own (§14.1).</remarks>
public sealed class ErpProtocolDocumentTests
{
    [Fact]
    public async Task The_callers_figures_are_the_ones_exchange_runs_on()
    {
        ImportOptions defaults = new();
        Dictionary<string, string> held = new()
        {
            ["requestTimeout"] = XmlConvert.ToString(ErpHop.AttemptTimeout),
            ["callTimeout"] = XmlConvert.ToString(ErpHop.TotalRequestTimeout),
            ["requestsPerCall"] = Text(ErpHop.MaxRetryAttempts + 1),
            ["maxAnswerBytes"] = Text(ErpHop.MaxAnswerBytes),
            ["catalogueLimit"] = Text(ICatalogImports.PageSize),
            ["stockLimit"] = Text(IStockImports.PageSize),
            ["productsEvery"] = XmlConvert.ToString(defaults.ProductsInterval),
            ["pricesEvery"] = XmlConvert.ToString(defaults.PricesInterval),
            ["stockEvery"] = XmlConvert.ToString(defaults.StockInterval),
            ["everythingAt"] = defaults.FullAt.ToString("HH:mm'Z'", CultureInfo.InvariantCulture),
            ["everythingAfterOutage"] = XmlConvert.ToString(defaults.FullAfterOutage),
            ["retryAfterFailure"] = XmlConvert.ToString(FlowPace.RetryDelay),
            ["documentRetryFirst"] = XmlConvert.ToString(TimeSpan.FromSeconds(SaleTurns.BackoffBaseSeconds)),
            ["documentRetryLast"] = XmlConvert.ToString(
                TimeSpan.FromSeconds(SaleTurns.BackoffBaseSeconds << SaleTurns.BackoffAttemptCap))
        };

        JsonObject caller = ((await DocumentAsync()).Extensions!["x-caller"] as JsonNodeExtension)!.Node.AsObject();

        caller.ToDictionary(member => member.Key, member => member.Value!.ToString()).ShouldBe(held, ignoreOrder: true);
    }

    [Fact]
    public async Task Each_limit_is_one_this_service_can_hold()
    {
        OpenApiDocument document = await DocumentAsync();
        IDictionary<string, IOpenApiParameter> parameters = document.Components!.Parameters!;

        document.Components.Schemas!["Cursor"].MaxLength.ShouldBe(ImportFlow.MaxCursorLength);
        document.Components.Schemas["ExternalId"].MaxLength.ShouldBe(Application.Journal.JournalKey.MaxLength);
        document.Components.Schemas["Batch"].MaxLength.ShouldBe(Application.Journal.JournalKey.MaxLength);
        string last = SaleDocument.MaxNumber.ToString(CultureInfo.InvariantCulture);
        parameters["DocumentNumber"].Schema!.Maximum.ShouldBe(last);
        document.Components.Schemas["StockPage"].Properties!["documentsThrough"].Maximum.ShouldBe(last);
        Maximum(parameters["CatalogueLimit"]).ShouldBeGreaterThanOrEqualTo(ICatalogImports.PageSize);
        Maximum(parameters["StockLimit"]).ShouldBeGreaterThanOrEqualTo(IStockImports.PageSize);
    }

    private static int Maximum(IOpenApiParameter parameter) =>
        int.Parse(parameter.Schema!.Maximum!, CultureInfo.InvariantCulture);

    private static string Text(int figure) => figure.ToString(CultureInfo.InvariantCulture);

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Platform.slnx")))
            root = root.Parent;

        await using FileStream stream = File.OpenRead(
            Path.Combine(root.ShouldNotBeNull().FullName, "docs", "protocols", "erp-exchange-v1.yaml"));
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        read.Diagnostic!.Errors.ShouldBeEmpty();

        return read.Document!;
    }
}
