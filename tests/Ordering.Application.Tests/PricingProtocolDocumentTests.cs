using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;
using Ordering.Infrastructure.Pricing;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>The pricing protocol's document names what the adapter sends, reads and runs on, and no more.</summary>
/// <remarks>ADR-347, as ADR-275 holds the carrier's: it is read by someone without this source.</remarks>
public sealed class PricingProtocolDocumentTests
{
    [Fact]
    public async Task The_routes_are_the_ones_the_adapter_asks()
    {
        string reservation = "/" + HttpPricingStep.ReservationPath(Guid.Empty)
            .Replace(Guid.Empty.ToString(), "{orderId}", StringComparison.Ordinal);

        (await DocumentAsync()).Paths
            .SelectMany(path => path.Value.Operations!.Keys.Select(method => $"{method} {path.Key}"))
            .ShouldBe(
                [
                    "POST /v1/quotes",
                    $"PUT {reservation}",
                    $"POST {reservation}/commit",
                    $"POST {reservation}/release"
                ],
                ignoreOrder: true);
    }

    [Theory]
    [InlineData("/v1/quotes")]
    [InlineData("/v1/reservations/{orderId}")]
    public async Task A_quote_and_a_reservation_take_one_body_and_give_one_set_of_answers(string path)
    {
        OpenApiOperation operation =
            (await DocumentAsync()).Paths[path].Operations!.ShouldHaveSingleItem().Value;

        operation.Responses!.Keys.Order(StringComparer.Ordinal).ShouldBe(["200", "401", "403", "422", "429", "503"]);
        Schema(operation.RequestBody!.Content).ShouldBe("QuoteRequest");
        Schema(operation.Responses["200"].Content).ShouldBe("Quote");
        Schema(operation.Responses["422"].Content).ShouldBe("Refusal");
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("release")]
    public async Task What_ends_a_reservation_has_no_body_and_one_answer_that_is_taken_for_done(string call)
    {
        OpenApiOperation operation = (await DocumentAsync())
            .Paths[$"/v1/reservations/{{orderId}}/{call}"].Operations!.ShouldHaveSingleItem().Value;

        operation.RequestBody.ShouldBeNull();
        operation.Responses!.Keys.Where(status => status.StartsWith('2')).ShouldBe(["204"]);
    }

    [Theory]
    [InlineData("QuoteRequest", "QuoteBody", "customerId,currency,subtotalMinor,lines,destination,codes")]
    [InlineData("Line", "LineBody", "productId,quantity,unit,amountMinor")]
    [InlineData("Destination", "DestinationBody", "postalCode,city,country")]
    [InlineData("Quote", "QuoteAnswer", "charges,discounts")]
    [InlineData("Charge", "ChargeAnswer", "kind,amountMinor")]
    [InlineData("Discount", "DiscountAnswer", "kind,amountMinor")]
    [InlineData("Refusal", "RefusalAnswer", "code,reason")]
    public async Task Each_body_has_the_members_of_the_record_the_adapter_writes_or_reads(
        string schema,
        string record,
        string required)
    {
        IOpenApiSchema documented = (await SchemasAsync())[schema];

        documented.Properties!.Keys.ShouldBe(Wire(record), ignoreOrder: true);
        documented.Required!.ShouldBe(required.Split(','), ignoreOrder: true);
    }

    [Fact]
    public async Task Every_width_and_bound_is_the_one_ordering_holds()
    {
        IDictionary<string, IOpenApiSchema> schemas = await SchemasAsync();

        schemas["OpenCode"].MaxLength.ShouldBe(OpenCode.MaxLength);
        schemas["Quote"].Properties!["charges"].MaxItems.ShouldBe(ExternalPricingHop.MaxCharges);
        schemas["Quote"].Properties!["discounts"].MaxItems.ShouldBe(ExternalPricingHop.MaxDiscounts);

        IDictionary<string, IOpenApiSchema> request = schemas["QuoteRequest"].Properties!;
        request["lines"].MaxItems.ShouldBe(OrderLimits.MaxLines);
        request["codes"].MaxItems.ShouldBe(OrderContentValidator<PlaceOrderCommand>.MaxCodes);
        request["codes"].Items!.MaxLength.ShouldBe(OrderContentValidator<PlaceOrderCommand>.CodeMaxLength);
        schemas["Line"].Properties!["quantity"].Maximum.ShouldBe(Text(OrderLimits.MaxQuantity));

        IDictionary<string, IOpenApiSchema> destination = schemas["Destination"].Properties!;
        destination["latitude"].Maximum.ShouldBe(Text(DeliveryDetails.MaxLatitude));
        destination["latitude"].Minimum.ShouldBe(Text(-DeliveryDetails.MaxLatitude));
        destination["longitude"].Maximum.ShouldBe(Text(DeliveryDetails.MaxLongitude));
        destination["longitude"].Minimum.ShouldBe(Text(-DeliveryDetails.MaxLongitude));
    }

    [Theory]
    [InlineData("delivery")]
    [InlineData("below-minimum-2")]
    [InlineData("Delivery")]
    [InlineData("a b")]
    [InlineData("a_b")]
    [InlineData("")]
    public async Task The_documents_open_code_is_the_alphabet_ordering_takes(string code) =>
        Regex.IsMatch(code, (await SchemasAsync())["OpenCode"].Pattern!).ShouldBe(OpenCode.Is(code));

    [Fact]
    public async Task The_callers_figures_are_the_ones_ordering_runs_on()
    {
        Dictionary<string, string> held = new()
        {
            ["requestTimeout"] = XmlConvert.ToString(ExternalPricingHop.AttemptTimeout),
            ["callTimeout"] = XmlConvert.ToString(ExternalPricingHop.TotalRequestTimeout),
            ["requestsPerCall"] = Text(ExternalPricingHop.MaxRetryAttempts + 1),
            ["maxAnswerBytes"] = Text(ExternalPricingHop.MaxAnswerBytes),
            ["settlementGiveUpAfter"] = XmlConvert.ToString(ExternalPricingHop.GiveUpAge)
        };

        JsonObject caller = ((await DocumentAsync()).Extensions!["x-caller"] as JsonNodeExtension)!.Node.AsObject();

        caller.ToDictionary(member => member.Key, member => member.Value!.ToString()).ShouldBe(held, ignoreOrder: true);
    }

    [Fact]
    public async Task Every_simulator_mapping_serves_the_documents_routes()
    {
        string[] routes =
        [
            .. (await DocumentAsync()).Paths.SelectMany(path => path.Value.Operations!.Keys.Select(method =>
                $"{method} {path.Key.Replace("{orderId}", Guid.Empty.ToString(), StringComparison.Ordinal)}"))
        ];
        HashSet<string> served = [];
        string[] files = Directory.GetFiles(PricingSimulator.Mappings(), "*.json");
        files.ShouldNotBeEmpty();

        foreach (string file in files)
        {
            using JsonDocument mapping = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement request = mapping.RootElement.GetProperty("Request");

            string pattern = request.GetProperty("Path").GetProperty("Matchers")[0].GetProperty("Pattern").GetString()!;
            string[] methods = [.. request.GetProperty("Methods").EnumerateArray().Select(m => m.GetString()!)];
            string[] matched =
            [
                .. routes.Where(route =>
                    methods.Contains(route.Split(' ')[0]) && Regex.IsMatch(route.Split(' ')[1], pattern))
            ];

            matched.ShouldNotBeEmpty(Path.GetFileName(file));
            served.UnionWith(matched);
        }

        served.ShouldBe(routes, ignoreOrder: true);
    }

    private static async Task<IDictionary<string, IOpenApiSchema>> SchemasAsync() =>
        (await DocumentAsync()).Components!.Schemas!;

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream = File.OpenRead(
            Path.Combine(PricingSimulator.RepositoryRoot(), "docs", "protocols", "pricing-v1.yaml"));
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        read.Diagnostic!.Errors.ShouldBeEmpty();

        return read.Document!;
    }

    private static string? Schema(IDictionary<string, OpenApiMediaType>? content)
    {
        content.ShouldNotBeNull().Keys.ShouldBe(["application/json"]);
        return content["application/json"].Schema.ShouldBeOfType<OpenApiSchemaReference>().Reference.Id;
    }

    private static string Text(IFormattable figure) => figure.ToString(null, CultureInfo.InvariantCulture);

    /// <summary>The members a wire record carries, named as the adapter's web serialiser names them.</summary>
    private static string[] Wire(string record) =>
    [
        .. typeof(HttpPricingStep)
            .GetNestedType(record, BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
    ];
}
