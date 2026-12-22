using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Receipts.Application.Fiscal;
using Receipts.Domain.Documents;
using Receipts.Infrastructure.Fiscal;
using Receipts.TestSupport;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>The receipt protocol's document names what the adapter sends, reads and runs on, and no more.</summary>
/// <remarks>ADR-357, as ADR-275 holds the carrier's: it is read by someone without this source.</remarks>
public sealed partial class ReceiptProtocolDocumentTests
{
    [Fact]
    public async Task The_one_route_is_the_one_the_adapter_asks()
    {
        OpenApiDocument document = await DocumentAsync();

        document.Paths
            .SelectMany(path => path.Value.Operations!.Keys.Select(method => $"{method} {path.Key}"))
            .ShouldBe([$"POST /{HttpFiscalChannel.Route}"]);

        OpenApiOperation issue = document.Paths.Single().Value.Operations!.Single().Value;
        Schema(issue.RequestBody!.Content).ShouldBe("ReceiptRequest");
        Schema(issue.Responses!["201"].Content).ShouldBe("IssuedReceipt");
        Schema(issue.Responses["422"].Content).ShouldBe("Refusal");

        // The two that end a receipt are the two with a body; every other is asked again unread.
        issue.Responses
            .Where(response => response.Value.Content is { Count: > 0 })
            .Select(response => response.Key)
            .ShouldBe(["201", "422"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("ReceiptRequest", "ReceiptBody", "refundedLines")]
    [InlineData("Seller", "SellerBody", "")]
    [InlineData("Payment", "PaymentBody", "channel,means")]
    [InlineData("Content", "ContentBody", "")]
    [InlineData("Line", "LineBody", "")]
    [InlineData("Charge", "ChargeBody", "")]
    [InlineData("RefundedLine", "RefundedLineBody", "")]
    [InlineData("IssuedReceipt", "IssuedAnswer", "verificationUrl,verificationCode")]
    [InlineData("Refusal", "RefusalAnswer", "")]
    public async Task Each_body_has_the_members_of_the_record_the_adapter_writes_or_reads(
        string schema,
        string record,
        string optional)
    {
        IOpenApiSchema documented = (await SchemasAsync())[schema];
        string[] members = Wire(record);

        documented.Properties!.Keys.ShouldBe(members, ignoreOrder: true);
        documented.Required!.ShouldBe(members.Except(optional.Split(',')), ignoreOrder: true);
    }

    [Fact]
    public async Task Every_width_is_the_one_receipts_holds()
    {
        IDictionary<string, IOpenApiSchema> schemas = await SchemasAsync();
        IDictionary<string, IOpenApiSchema> issued = schemas["IssuedReceipt"].Properties!;

        schemas["OpenCode"].MaxLength.ShouldBe(OpenCode.MaxLength);
        schemas["ReceiptRequest"].Properties!["saleReference"].MaxLength
            .ShouldBe(ReceiptLimits.MaxFiscalReferenceLength);
        schemas["Payment"].Properties!["reference"].MaxLength.ShouldBe(PaymentLimits.MaxReferenceLength);
        schemas["Payment"].Properties!["channel"].MaxLength.ShouldBe(PaymentLimits.MaxChannelNameLength);
        schemas["Seller"].Properties!["name"].MaxLength.ShouldBe(FiscalOptions.MaxSellerNameLength);
        schemas["Seller"].Properties!["taxId"].MaxLength.ShouldBe(FiscalOptions.MaxSellerTaxIdLength);
        issued["fiscalReference"].MaxLength.ShouldBe(ReceiptLimits.MaxFiscalReferenceLength);
        issued["verificationUrl"].MaxLength.ShouldBe(ReceiptLimits.MaxVerificationLength);
        issued["verificationCode"].MaxLength.ShouldBe(ReceiptLimits.MaxVerificationLength);
    }

    [Theory]
    [InlineData("unknown-tax-category")]
    [InlineData("closed-2")]
    [InlineData("Closed")]
    [InlineData("a b")]
    [InlineData("a_b")]
    [InlineData("")]
    public async Task The_documents_open_code_is_the_alphabet_receipts_takes(string code) =>
        Regex.IsMatch(code, (await SchemasAsync())["OpenCode"].Pattern!).ShouldBe(OpenCode.Is(code));

    [Fact]
    public async Task The_callers_figures_are_the_ones_receipts_runs_on()
    {
        Dictionary<string, string> held = new()
        {
            ["requestTimeout"] = XmlConvert.ToString(FiscalHop.AttemptTimeout),
            ["callTimeout"] = XmlConvert.ToString(FiscalHop.TotalRequestTimeout),
            ["requestsPerCall"] = Text(FiscalHop.MaxRetryAttempts + 1),
            ["maxAnswerBytes"] = Text(FiscalHop.MaxAnswerBytes),
            ["giveUpAfter"] = XmlConvert.ToString(new FiscalOptions().GiveUpAge)
        };

        JsonObject caller = ((await DocumentAsync()).Extensions!["x-caller"] as JsonNodeExtension)!.Node.AsObject();

        caller.ToDictionary(member => member.Key, member => member.Value!.ToString()).ShouldBe(held, ignoreOrder: true);
    }

    [Fact]
    public void A_whole_batch_of_calls_ends_inside_its_lease() =>
        (FiscalHop.TotalRequestTimeout * ReceiptClaims.BatchSize)
            .ShouldBeLessThan(TimeSpan.FromSeconds(ReceiptClaims.LeaseSeconds));

    [Fact]
    public void Every_simulator_mapping_serves_the_route_and_the_slow_one_outlasts_a_request()
    {
        string[] files = Directory.GetFiles(SimulatorMappings.Directory(), "*.json");
        files.ShouldNotBeEmpty();

        foreach (string file in files)
        {
            using JsonDocument mapping = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement request = mapping.RootElement.GetProperty("Request");

            request.GetProperty("Path").GetProperty("Matchers")[0].GetProperty("Pattern").GetString()
                .ShouldBe($"/{HttpFiscalChannel.Route}", Path.GetFileName(file));
            request.GetProperty("Methods").EnumerateArray().Select(m => m.GetString()).ShouldBe(["POST"]);
        }

        using JsonDocument slow =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(SimulatorMappings.Directory(), "slow.json")));
        TimeSpan delay = TimeSpan.FromMilliseconds(
            slow.RootElement.GetProperty("Response").GetProperty("Delay").GetInt32());
        delay.ShouldBeGreaterThan(FiscalHop.AttemptTimeout);
    }

    [Fact]
    public void The_simulator_image_tag_is_the_WireMock_Net_pin()
    {
        string root = SimulatorMappings.RepositoryRoot();
        string? pin = XDocument
            .Load(Path.Combine(root, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .SingleOrDefault(e => (string?)e.Attribute("Include") == "WireMock.Net")
            ?.Attribute("Version")?.Value;

        pin.ShouldNotBeNullOrWhiteSpace();
        SimulatorImage()
            .Matches(File.ReadAllText(Path.Combine(root, "deploy", "compose", "services", "receipts.yml")))
            .ShouldHaveSingleItem()
            .Groups["tag"].Value.ShouldBe(pin);
    }

    private static async Task<IDictionary<string, IOpenApiSchema>> SchemasAsync() =>
        (await DocumentAsync()).Components!.Schemas!;

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream = File.OpenRead(
            Path.Combine(SimulatorMappings.RepositoryRoot(), "docs", "protocols", "receipt-v1.yaml"));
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

    private static string Text(int figure) => figure.ToString(CultureInfo.InvariantCulture);

    /// <summary>The members a wire record carries, named as the adapter's web serialiser names them.</summary>
    private static string[] Wire(string record) =>
    [
        .. typeof(HttpFiscalChannel)
            .GetNestedType(record, BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
    ];

    [GeneratedRegex(@"^\s*image:\s*sheyenrath/wiremock\.net:(?<tag>\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex SimulatorImage();
}
