using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Common.Application;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Shipping.Application.Carrier;
using Shipping.Infrastructure.Carrier;
using Shipping.Infrastructure.Tracking;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>The carrier protocol's document names what the adapter sends, reads and runs on, and no more.</summary>
/// <remarks>ADR-275: the document is read by someone without this source, so its figures are held here.</remarks>
public sealed partial class CarrierProtocolDocumentTests
{
    private static readonly string Root = SimulatorMappings.RepositoryRoot();

    // Each call the adapter makes: its answers, the record it writes, and per answer the record and what it needs.
    [Theory]
    [InlineData(
        "POST /v1/shipments",
        "201 401 403 422 429 503",
        "BookBody",
        "201:BookAnswer:status,reference,trackingNumber 422:BookAnswer:status,code")]
    [InlineData(
        "POST /v1/shipments/{reference}/cancel",
        "200 401 403 409 429 503",
        null,
        "200:CancelAnswer:status 409:CancelAnswer:status")]
    [InlineData("GET /v1/shipments/{reference}/events", "200 401 403 404 429 503", null, "200:EventsAnswer:events")]
    public async Task Each_call_has_the_documents_method_answers_and_body_shapes(
        string call,
        string statuses,
        string? request,
        string answers)
    {
        OpenApiDocument document = await DocumentAsync();
        string[] parts = call.Split(' ');
        (HttpMethod method, OpenApiOperation operation) =
            document.Paths[parts[1]].Operations!.ShouldHaveSingleItem();

        method.Method.ShouldBe(parts[0]);
        operation.Responses!.Keys.Order(StringComparer.Ordinal).ShouldBe(statuses.Split(' '));

        if (request is null)
            operation.RequestBody.ShouldBeNull($"{call} sends no body");
        else
            Body(operation.RequestBody!.Content).Properties!.Keys.ShouldBe(Wire(request), ignoreOrder: true);

        foreach (string[] answer in answers.Split(' ').Select(a => a.Split(':')))
        {
            IOpenApiSchema schema = Body(operation.Responses[answer[0]].Content);
            schema.Properties!.Keys.ShouldBe(Wire(answer[1]), ignoreOrder: true, $"{call} {answer[0]} is read whole");
            schema.Required!.ShouldBe(answer[2].Split(','), ignoreOrder: true, $"{call} {answer[0]} needs these");
        }
    }

    [Fact]
    public async Task The_document_declares_exactly_the_routes_the_adapter_calls()
    {
        // The adapter's own request lines, read from its source.
        string adapter = File.ReadAllText(
            Path.Combine(
                Root,
                "src",
                "Services",
                "Shipping",
                "Shipping.Infrastructure",
                "Carrier",
                "HttpCarrierGateway.cs"));
        string[] called = [.. AdapterRoute()
            .Matches(adapter)
            .Select(m => m.Groups["method"].Value.ToUpperInvariant() + " /" +
                Placeholder().Replace(m.Groups["route"].Value, "{reference}"))];

        called.Length.ShouldBe(RequestBuilt().Count(adapter), "a request is built in a way the pattern does not read");
        (await DocumentAsync()).Paths
            .SelectMany(path => path.Value.Operations!.Keys.Select(method => $"{method.Method} {path.Key}"))
            .ShouldBe(called, ignoreOrder: true);
    }

    [Fact]
    public async Task An_address_and_an_event_have_the_documents_shapes()
    {
        IDictionary<string, IOpenApiSchema> schemas = (await DocumentAsync()).Components!.Schemas!;

        schemas["Address"].Properties!.Keys.ShouldBe(Wire("AddressBody"), ignoreOrder: true);
        schemas["Event"].Properties!.Keys.ShouldBe(Wire("EventAnswer"), ignoreOrder: true);
        schemas["Event"].Required!.ShouldBe(Wire("EventAnswer"), ignoreOrder: true);
    }

    [Fact]
    public async Task Every_width_and_bound_is_the_one_shipping_holds()
    {
        IDictionary<string, IOpenApiSchema> schemas = (await DocumentAsync()).Components!.Schemas!;

        schemas["Reference"].MaxLength.ShouldBe(CarrierLimits.MaxReferenceLength);
        schemas["Booking"].Properties!["trackingNumber"].MaxLength.ShouldBe(CarrierLimits.MaxTrackingNumberLength);
        schemas["Refusal"].Properties!["code"].MaxLength.ShouldBe(CarrierLimits.MaxReasonLength);
        schemas["Event"].Properties!["id"].MaxLength.ShouldBe(CarrierLimits.MaxCarrierEventIdLength);
        schemas["Events"].Properties!["events"].MaxItems.ShouldBe(CarrierHop.MaxEventsPerPage);

        IDictionary<string, IOpenApiSchema> address = schemas["Address"].Properties!;
        address["line1"].MaxLength.ShouldBe(AddressLimits.MaxLineLength);
        address["line2"].MaxLength.ShouldBe(AddressLimits.MaxLineLength);
        address["city"].MaxLength.ShouldBe(AddressLimits.MaxCityLength);
        address["postalCode"].MaxLength.ShouldBe(AddressLimits.MaxPostalCodeLength);
        address["country"].Pattern.ShouldBe($"^[A-Z]{{{AddressLimits.CountryLength}}}$");
        address["apartment"].MaxLength.ShouldBe(AddressLimits.MaxUnitLength);
        address["entrance"].MaxLength.ShouldBe(AddressLimits.MaxUnitLength);
        address["floor"].MaxLength.ShouldBe(AddressLimits.MaxUnitLength);
        address["entryCode"].MaxLength.ShouldBe(AddressLimits.MaxEntryCodeLength);
        address["courierComment"].MaxLength.ShouldBe(AddressLimits.MaxCourierCommentLength);

        decimal step = new(1, 0, 0, false, AddressLimits.CoordinateScale);
        foreach ((string member, decimal bound) in (ValueTuple<string, decimal>[])
            [("latitude", AddressLimits.MaxLatitude), ("longitude", AddressLimits.MaxLongitude)])
        {
            address[member].Minimum.ShouldBe(Text(-bound), member);
            address[member].Maximum.ShouldBe(Text(bound), member);
            address[member].MultipleOf.ShouldBe(step, member);
        }
    }

    [Fact]
    public async Task The_callers_figures_are_the_ones_a_deployment_runs_on()
    {
        // The defaults, which every deployment runs on (ADR-157).
        CarrierPacingOptions pacing = new();
        Dictionary<string, string> held = new()
        {
            ["pollInterval"] = XmlConvert.ToString(pacing.TrackingPollInterval),
            ["readsAtOnce"] = Text(pacing.TrackingClaimBatchSize),
            ["trackedFor"] = XmlConvert.ToString(TrackingWorker.GiveUpAge),
            ["requestTimeout"] = XmlConvert.ToString(CarrierHop.AttemptTimeout),
            ["callTimeout"] = XmlConvert.ToString(CarrierHop.TotalRequestTimeout),
            ["requestsPerCall"] = Text(CarrierHop.MaxRetryAttempts + 1),
            ["maxAnswerBytes"] = Text(CarrierHop.MaxAnswerBytes),
            ["clockSkew"] = XmlConvert.ToString(CarrierHop.MaxClockSkew)
        };

        JsonObject caller = ((await DocumentAsync()).Extensions!["x-caller"] as JsonNodeExtension)!.Node.AsObject();

        caller.ToDictionary(member => member.Key, member => member.Value!.ToString()).ShouldBe(held, ignoreOrder: true);
    }

    [Theory]
    [InlineData("TRK 12 34")]
    [InlineData("1Z999-AA_10")]
    [InlineData("KZ-ӘҒҚ-0042")]
    [InlineData("7")]
    [InlineData("TRK -1")]
    [InlineData("TRK  12")]
    [InlineData(" TRK1")]
    [InlineData("TRK1-")]
    [InlineData("TRK.1")]
    [InlineData("https://evil.example/track")]
    [InlineData("TRKʺ1")]
    [InlineData("")]
    public async Task The_documents_tracking_number_is_the_alphabet_the_adapter_takes(string number)
    {
        string pattern = (await DocumentAsync()).Components!.Schemas!["Booking"].Properties!["trackingNumber"].Pattern!;

        Regex.IsMatch(number, pattern).ShouldBe(PlainReference.IsWellFormed(number));
    }

    [Fact]
    public async Task Every_simulator_mapping_serves_a_route_the_document_declares()
    {
        Regex[] declared = [.. (await DocumentAsync()).Paths.Keys
            .Select(path => new Regex("^" + path.Replace("{reference}", "[^/]+", StringComparison.Ordinal) + "$"))];
        string[] files = Directory.GetFiles(SimulatorMappings.Directory(), "*.json");
        files.ShouldNotBeEmpty();

        foreach (string file in files)
        {
            using JsonDocument mapping = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement matcher = mapping.RootElement
                .GetProperty("Request").GetProperty("Path").GetProperty("Matchers")[0];

            // A wildcard, or the one expression's optional order id, stands for the rest of a reference.
            string served = matcher.GetProperty("Pattern").GetString()!
                .Replace("(-[^/]+)?", "x", StringComparison.Ordinal)
                .Replace("*", "x", StringComparison.Ordinal)
                .Trim('^', '$');
            declared.ShouldContain(route => route.IsMatch(served), $"{Path.GetFileName(file)} serves {served}");
        }
    }

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream = File.OpenRead(Path.Combine(Root, "docs", "protocols", "carrier-v1.yaml"));
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        read.Diagnostic!.Errors.ShouldBeEmpty();

        return read.Document!;
    }

    private static IOpenApiSchema Body(IDictionary<string, OpenApiMediaType>? content)
    {
        content.ShouldNotBeNull().Keys.ShouldBe(["application/json"]);
        return content["application/json"].Schema!;
    }

    private static string Text(int figure) => figure.ToString(CultureInfo.InvariantCulture);

    private static string Text(decimal figure) => figure.ToString(CultureInfo.InvariantCulture);

    /// <summary>The members a wire record carries, named as the adapter's web serialiser names them.</summary>
    private static string[] Wire(string record) =>
    [
        .. typeof(CarrierHop).Assembly
            .GetType("Shipping.Infrastructure.Carrier.HttpCarrierGateway", throwOnError: true)!
            .GetNestedType(record, BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
    ];

    [GeneratedRegex("""HttpMethod\.(?<method>\w+),\s*\$?"(?<route>v1/[^"]*)"\)""")]
    private static partial Regex AdapterRoute();

    [GeneratedRegex(@"\bHttpRequestMessage\s+\w+\s*=\s*new\b")]
    private static partial Regex RequestBuilt();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Placeholder();
}
