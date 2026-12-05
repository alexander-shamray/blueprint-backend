using System.Text.Json;
using System.Text.RegularExpressions;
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

        // The adapter's own request lines, read from its source. Routes only: methods and bodies are not compared.
        string adapter = File.ReadAllText(
            Path.Combine(
                Root, "src", "Services", "Payments", "Payments.Infrastructure", "Provider", "HttpPaymentProvider.cs"));
        string[] called = [.. AdapterRoute()
            .Matches(adapter)
            .Select(m => "/" + Placeholder().Replace(m.Groups["route"].Value, "{reference}"))
            .Distinct()
            .Order(StringComparer.Ordinal)];

        string[] declared = [.. DocumentPath()
            .Matches(document)
            .Select(m => m.Groups["path"].Value)
            .Order(StringComparer.Ordinal)];

        // Every request the adapter builds is one the pattern read, so a route spelt another way fails here.
        AdapterRoute().Count(adapter).ShouldBe(RequestBuilt().Count(adapter));
        called.Length.ShouldBe(6, "the pattern below has stopped finding the adapter's requests");
        declared.ShouldBe(called);
    }

    [Fact]
    public void Every_simulator_mapping_serves_a_route_the_document_declares()
    {
        string document = File.ReadAllText(Path.Combine(Root, "docs", "protocols", "payment-provider-v2.yaml"));
        Regex[] declared = [.. DocumentPath()
            .Matches(document)
            .Select(m => Regex.Escape(m.Groups["path"].Value))
            .Select(path => new Regex("^" + path.Replace(@"\{reference}", "[^/]+", StringComparison.Ordinal) + "$"))];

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

    [GeneratedRegex("""^        "(?<status>\d{3})":""", RegexOptions.Multiline)]
    private static partial Regex WebhookAnswer();

    [GeneratedRegex("""new\(HttpMethod\.(Get|Post), \$?"(?<route>v2/[^"]*)"\)""")]
    private static partial Regex AdapterRoute();

    [GeneratedRegex(@"\bHttpRequestMessage\s+\w+\s*=\s*new\b")]
    private static partial Regex RequestBuilt();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^  (?<path>/v2/\S*):\s*$", RegexOptions.Multiline)]
    private static partial Regex DocumentPath();

    [GeneratedRegex(@"^\| `(?<digits>\d\d)` \|", RegexOptions.Multiline)]
    private static partial Regex ReadmeRow();

    [GeneratedRegex(@"\(\\\\d\*0\)\?(?<digit>\d)")]
    private static partial Regex MappingDigit();
}
