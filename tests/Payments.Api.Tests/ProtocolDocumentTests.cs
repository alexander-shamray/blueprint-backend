using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Payments.Infrastructure.Provider;
using Payments.TestSupport;
using Shouldly;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>The protocol's document, the simulator's mappings and its README name the same things.</summary>
/// <remarks>ADR-234: a document nothing reads is the one that falls behind the adapter.</remarks>
public sealed partial class ProtocolDocumentTests
{
    private static readonly string Root = SimulatorMappings.RepositoryRoot();

    [Fact]
    public void The_document_declares_exactly_the_routes_the_adapter_calls()
    {
        string document = File.ReadAllText(Path.Combine(Root, "docs", "protocols", "payment-provider-v2.yaml"));

        // The adapter's own request lines, read from its source; the next test compares methods and bodies.
        string adapter = File.ReadAllText(
            Path.Combine(
                Root,
                "src",
                "Services",
                "Payments",
                "Payments.Infrastructure",
                "Provider",
                "HttpPaymentProvider.cs"));
        string[] called = [.. AdapterRoute()
            .Matches(adapter)
            .Select(m => "/" + Placeholder().Replace(
                m.Groups["route"].Value,
                p => p.Value.Contains("key", StringComparison.Ordinal) ? "{key}" : "{reference}"))
            .Distinct()
            .Order(StringComparer.Ordinal)];

        string[] declared = [.. DocumentPath()
            .Matches(document)
            .Select(m => m.Groups["path"].Value)
            .Order(StringComparer.Ordinal)];

        // Every request the adapter builds is one the pattern read, so a route spelt another way fails here.
        AdapterRoute().Count(adapter).ShouldBe(RequestBuilt().Count(adapter));
        called.Length.ShouldBe(7, "the pattern below has stopped finding the adapter's requests");
        declared.ShouldBe(called);
    }

    /// <summary>Each call the adapter makes: its answers, the record it writes and those it reads them into.</summary>
    /// <remarks>A null record is no body; 409 is the key's refusal, the document's KeyReused (ADR-234).</remarks>
    private static readonly (string Call, string Statuses, string? Request, string Answers)[] Table =
    [
        ("get /v2/capabilities", "200", null, "200:CapabilitiesAnswer"),
        ("post /v2/payments", "201 402 409", "StartBody", "201:PaymentAnswer 402:PaymentAnswer"),
        ("get /v2/payments/{reference}", "200 404", null, "200:PaymentView"),
        ("get /v2/starts/{key}", "200 404", null, "200:PaymentView"),
        ("post /v2/payments/{reference}/capture", "200 402 409", "AmountBody", "200:StatusAnswer 402:StatusAnswer"),
        ("post /v2/payments/{reference}/void", "200 409", null, "200:StatusAnswer"),
        (
            "post /v2/payments/{reference}/refunds",
            "201 202 402 409",
            "RefundBody",
            "201:StatusAnswer 202:StatusAnswer 402:StatusAnswer"),
    ];

    public static TheoryData<string, string, string?, string> Calls() =>
        new(Table.Select(row => new TheoryDataRow<string, string, string?, string>(
            row.Call,
            row.Statuses,
            row.Request,
            row.Answers)));

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Each_call_has_the_documents_method_answers_and_body_shapes(
        string call,
        string statuses,
        string? request,
        string answers)
    {
        OpenApiDocument document = await DocumentAsync();
        string[] parts = call.Split(' ');
        HttpMethod method = new(parts[0].ToUpperInvariant());

        document.Paths.ShouldContainKey(parts[1]);
        IOpenApiPathItem path = document.Paths[parts[1]];
        path.Operations!.Keys.ShouldHaveSingleItem().ShouldBe(method, $"{parts[1]} is called with {method} alone");
        OpenApiOperation operation = path.Operations[method];

        operation.Responses!.Keys.Order(StringComparer.Ordinal).ShouldBe(statuses.Split(' '));

        if (request is null)
            operation.RequestBody.ShouldBeNull($"{call} sends no body");
        else
            Body(operation.RequestBody!.Content).ShouldWrite(Wire(request), call);

        foreach (string answer in answers.Split(' '))
        {
            string[] pair = answer.Split(':');
            Body(operation.Responses[pair[0]].Content).ShouldRequireOnly(Wire(pair[1]), $"{call} {pair[0]}");
        }
    }

    [Fact]
    public async Task No_answer_record_reads_a_member_the_document_never_declares_for_it()
    {
        // One record may read several answers, a decline's code beside a capture's status, so the bound is the union.
        OpenApiDocument document = await DocumentAsync();
        Dictionary<string, HashSet<string>> declared = new(StringComparer.Ordinal);

        foreach ((string call, _, _, string answers) in Table)
        {
            string[] parts = call.Split(' ');
            HttpMethod method = new(parts[0].ToUpperInvariant());
            OpenApiOperation operation = document.Paths[parts[1]].Operations![method];

            foreach (string answer in answers.Split(' '))
            {
                string[] pair = answer.Split(':');
                IOpenApiSchema schema = Body(operation.Responses![pair[0]].Content);
                if (!declared.TryGetValue(pair[1], out HashSet<string>? members))
                    declared[pair[1]] = members = new(StringComparer.Ordinal);

                members.UnionWith(schema.Properties?.Keys ?? []);
            }
        }

        foreach ((string record, HashSet<string> members) in declared)
            Wire(record).ShouldBeSubsetOf(members, $"{record} reads a member no answer it reads declares");
    }

    [Fact]
    public async Task A_notification_and_the_nested_answers_have_the_documents_shapes()
    {
        OpenApiDocument document = await DocumentAsync();

        OpenApiOperation notify = document.Webhooks!["notification"].Operations![HttpMethod.Post];
        Body(notify.RequestBody!.Content).ShouldRead(Wire("NotificationBody"), "the notification");
        document.Components!.Schemas!["Action"].ShouldRead(Wire("ActionAnswer"), "an action");
        document.Components.Schemas["RefundView"].ShouldRead(Wire("RefundView"), "a refund");
        document.Components.Schemas["Payment"].Properties!.Keys.ShouldContain("action");
        document.Components.Schemas["PaymentView"].Properties!.Keys.ShouldContain("refunds");
    }

    [Fact]
    public void Every_wire_record_of_the_adapter_is_compared()
    {
        // A record added to the adapter and missing from the two tests above would be a shape nobody compares.
        string[] compared =
        [
            "ActionAnswer",
            "AmountBody",
            "CapabilitiesAnswer",
            "NotificationBody",
            "PaymentAnswer",
            "PaymentView",
            "RefundBody",
            "RefundView",
            "StartBody",
            "StatusAnswer",
        ];

        Adapter.GetNestedTypes(System.Reflection.BindingFlags.NonPublic)
            .Where(t => t.Name.EndsWith("Body", StringComparison.Ordinal) ||
                        t.Name.EndsWith("Answer", StringComparison.Ordinal) ||
                        t.Name.EndsWith("View", StringComparison.Ordinal))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ShouldBe(compared);
    }

    [Fact]
    public async Task Capabilities_require_the_four_and_offer_the_read_by_start_key()
    {
        // docs/protocols/README.md, Changing a version: an optional member is an addition, a required one is not.
        IOpenApiSchema capabilities = (await DocumentAsync()).Components!.Schemas!["Capabilities"];

        capabilities.Required!.Order(StringComparer.Ordinal)
            .ShouldBe(["holdBeforeCapture", "partialCapture", "partialRefund", "void"]);
        capabilities.Properties!.Keys.ShouldContain("readByKey");
    }

    [Fact]
    public void Every_simulator_mapping_serves_a_route_the_document_declares()
    {
        string document = File.ReadAllText(Path.Combine(Root, "docs", "protocols", "payment-provider-v2.yaml"));
        Regex[] declared = [.. DocumentPath()
            .Matches(document)
            .Select(m => Regex.Escape(m.Groups["path"].Value))
            .Select(path => new Regex("^" + EscapedPlaceholder().Replace(path, "[^/]+") + "$"))];

        string[] files = Directory.GetFiles(SimulatorMappings.Directory(), "*.json");
        files.ShouldNotBeEmpty();

        foreach (string file in files)
        {
            using JsonDocument mapping = JsonDocument.Parse(File.ReadAllText(file));
            string pattern = mapping.RootElement
                .GetProperty("Request").GetProperty("Path").GetProperty("Matchers")[0]
                .GetProperty("Pattern").GetString()!;

            // A wildcard stands for one reference.
            string sample = pattern.Replace("*", "x", StringComparison.Ordinal);
            declared.ShouldContain(r => r.IsMatch(sample), $"{Path.GetFileName(file)} serves {pattern}");
        }
    }

    [Fact]
    public void Every_mapping_loads_into_the_engine_the_simulator_runs()
    {
        using WireMockServer server =
            WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

        server.ReadStaticMappings(SimulatorMappings.Directory());

        server.Mappings.Count(m => !m.IsAdminInterface)
            .ShouldBe(Directory.GetFiles(SimulatorMappings.Directory(), "*.json").Length);
    }

    [Fact]
    public void The_readme_scripts_every_ending_a_mapping_scripts_and_no_other()
    {
        string readme = File.ReadAllText(
            Path.Combine(Root, "deploy", "compose", "psp-simulator", "README.md"));
        string[] documented = [.. ReadmeRow().Matches(readme).Select(m => m.Groups["digits"].Value).Order()];

        // The digit each start mapping's body pattern ends on, as the mapping spells it.
        string[] scripted = [.. Directory
            .GetFiles(SimulatorMappings.Directory(), "start-*.json")
            .Select(file => MappingDigit().Match(File.ReadAllText(file)))
            .Where(m => m.Success)
            .Select(m => "0" + m.Groups["digit"].Value)
            .Order()];

        scripted.ShouldNotBeEmpty();
        scripted.ShouldBeUnique();
        documented.ShouldBe(scripted);
    }

    [Fact]
    public void The_webhook_documents_every_answer_the_ingress_gives_a_sender()
    {
        string document = File.ReadAllText(Path.Combine(Root, "docs", "protocols", "payment-provider-v2.yaml"));
        int from = document.IndexOf("\nwebhooks:", StringComparison.Ordinal);
        int to = document.IndexOf("\ncomponents:", StringComparison.Ordinal);
        from.ShouldBeGreaterThan(0);
        to.ShouldBeGreaterThan(from);

        // ADR-241: taken, refused, a reference Payments does not hold yet, too large, and over the channel's budget.
        string[] answers = [.. WebhookAnswer().Matches(document[from..to]).Select(m => m.Groups["status"].Value)];
        answers.ShouldBe(["204", "401", "409", "413", "429"]);
    }

    private static Type Adapter =>
        typeof(PaymentChannelSettings).Assembly.GetType("Payments.Infrastructure.Provider.HttpPaymentProvider", true)!;

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream =
            File.OpenRead(Path.Combine(Root, "docs", "protocols", "payment-provider-v2.yaml"));
        ReadResult read = await OpenApiDocument.LoadAsync(
            stream,
            "yaml",
            settings,
            TestContext.Current.CancellationToken);

        read.Diagnostic!.Errors.ShouldBeEmpty();
        return read.Document!;
    }

    private static IOpenApiSchema Body(IDictionary<string, OpenApiMediaType>? content)
    {
        content.ShouldNotBeNull();
        content.Keys.ShouldBe(["application/json"]);
        return content["application/json"].Schema!;
    }

    /// <summary>The members a wire record carries, named as the adapter's web serialiser names them.</summary>
    private static string[] Wire(string record) =>
    [
        .. Adapter.GetNestedType(record, System.Reflection.BindingFlags.NonPublic)!
            .GetProperties()
            .Where(p => p.Name != "EqualityContract")
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .Order(StringComparer.Ordinal),
    ];

    [GeneratedRegex("""^        "(?<status>\d{3})":""", RegexOptions.Multiline)]
    private static partial Regex WebhookAnswer();

    [GeneratedRegex("""new\(HttpMethod\.(Get|Post), \$?"(?<route>v2/[^"]*)"\)""")]
    private static partial Regex AdapterRoute();

    [GeneratedRegex(@"\bHttpRequestMessage\s+\w+\s*=\s*new\b")]
    private static partial Regex RequestBuilt();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\\\{[^}]+\}")]
    private static partial Regex EscapedPlaceholder();

    [GeneratedRegex(@"^  (?<path>/v2/\S*):\s*$", RegexOptions.Multiline)]
    private static partial Regex DocumentPath();

    [GeneratedRegex(@"^\| `(?<digits>\d\d)` \|", RegexOptions.Multiline)]
    private static partial Regex ReadmeRow();

    [GeneratedRegex(@"\(\\\\d\*0\)\?(?<digit>\d)")]
    private static partial Regex MappingDigit();
}

/// <summary>A schema held to a wire record's members.</summary>
file static class SchemaShape
{
    /// <summary>What the adapter writes: exactly the schema's members, so nothing it sends is undocumented.</summary>
    public static void ShouldWrite(this IOpenApiSchema schema, string[] members, string what) =>
        schema.Properties!.Keys.Order(StringComparer.Ordinal).ToArray().ShouldBe(members, Case.Sensitive, what);

    /// <summary>What the adapter reads from one schema: every member it requires, and none it never names.</summary>
    public static void ShouldRead(this IOpenApiSchema schema, string[] members, string what)
    {
        members.ShouldBeSubsetOf(schema.Properties?.Keys ?? [], $"{what} reads a member the document never names");
        schema.ShouldRequireOnly(members, what);
    }

    /// <summary>Every member the schema requires is one the record reads.</summary>
    public static void ShouldRequireOnly(this IOpenApiSchema schema, string[] members, string what) =>
        (schema.Required ?? new HashSet<string>()).ShouldBeSubsetOf(members, $"{what} ignores a required member");
}
