using System.Text.RegularExpressions;
using Common.TestSupport;
using Common.Web;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>The composite form's stress override says what the default form's says (ADR-242).</summary>
/// <remarks>A prefix cannot be merged from another file, so the keys are written twice, and a value raised in one
/// file alone would have the two forms measured under different settings with nothing to show it. The owner is
/// <see cref="StressOverride.Path"/>'s file.</remarks>
public sealed partial class StressOverrideTests
{
    private const RegexOptions Lines = RegexOptions.Multiline;

    private static readonly string Composite = Path.Combine(
        Path.GetDirectoryName(StressOverride.Path)!,
        "docker-compose.composite.stress.yml");

    private static readonly string Owner = Path.GetFileName(StressOverride.Path);

    // ADR-170's service, and the gateway as it reaches it here: the port the defaults give it in the one container.
    private const string Generator = "k6";

    private static readonly string Edge = "http://composite:" +
        HealthProbe.PortOf(CompositeHost.EndpointsOf(CompositeHost.Configuration([]), "gateway"));

    [Fact]
    public void Every_key_the_stress_override_gives_a_host_is_given_it_here_under_its_prefix_and_no_other()
    {
        // The keys are read in the one form both files write them, so a line in another form is refused here
        // rather than left out of the comparison on both sides.
        foreach (string file in (string[])[StressOverride.Path, Composite])
        {
            File.ReadLines(file)
                .Where(line => line.Contains("__", StringComparison.Ordinal) && !Comment().IsMatch(line))
                .ShouldAllBe(line => Entry().IsMatch(line), $"{Path.GetFileName(file)} sets a key in another form");
        }

        List<string> owned = Services(StressOverride.Path)
            .SelectMany(service => Entry().Matches(service.Value).Select(entry =>
                $"{CompositeHost.HostsSection}__{service.Key}__{Pair(entry)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        owned.ShouldNotBeEmpty($"{Owner} gives no host a key, so nothing below was checked");

        Entry().Matches(Services(Composite)["composite"])
            .Select(Pair)
            .Order(StringComparer.Ordinal)
            .ToList()
            .ShouldBe(owned, $"`composite` in {Path.GetFileName(Composite)} and the hosts in {Owner} differ");
    }

    [Fact]
    public void The_one_process_is_sampled_as_each_host_of_the_default_form_is()
    {
        string owner = Sampling().Match(File.ReadAllText(StressOverride.Path)).Value;

        owner.ShouldNotBeEmpty($"{Owner} has no trace-sampling anchor");
        Sampling().Match(File.ReadAllText(Composite)).Value.ShouldBe(owner);

        // The merge and nothing else beside the hosts' keys: a key written after it would outrank the anchor's.
        Services(Composite)["composite"].Split('\n')
            .Select(line => line.TrimEnd())
            .Where(line => line.StartsWith("      ", StringComparison.Ordinal) && !Entry().IsMatch(line))
            .ShouldBe(["      <<: *trace-sampling"]);
    }

    [Fact]
    public void Every_service_the_stress_override_names_that_is_no_host_is_extended_from_it()
    {
        List<string> rest = Services(StressOverride.Path)
            .Where(service => !HostTable.All.Any(row => row.Key == service.Key))
            .Select(service => service.Key)
            .ToList();

        rest.ShouldNotBeEmpty($"{Owner} names no service beside the hosts, so nothing below was checked");

        Dictionary<string, string> here = Services(Composite);

        foreach (string service in rest)
        {
            here.ShouldContainKey(service);

            // Beside the line that extends it, only the generator's address: any other line would outrank the
            // owner's value for the same key.
            here[service].Split('\n').Skip(1)
                .Select(line => line.TrimEnd())
                .Where(line => line.Length > 0 && !Comment().IsMatch(line))
                .ShouldBe(
                    service == Generator
                        ? [Extends(service), "    environment:", $"      - BASE_URL={Edge}"]
                        : [Extends(service)]);
        }
    }

    private static string Extends(string service) => $"    extends: {{ file: {Owner}, service: {service} }}";

    private static string Pair(Match entry) => $"{entry.Groups["key"].Value}={entry.Groups["value"].Value}";

    private static Dictionary<string, string> Services(string file)
    {
        string yaml = File.ReadAllText(file);
        List<Match> keys = ServiceKey().Matches(yaml).ToList();

        return keys
            .Select((key, at) => (key, end: at + 1 < keys.Count ? keys[at + 1].Index : yaml.Length))
            .ToDictionary(entry => entry.key.Groups["name"].Value, entry => yaml[entry.key.Index..entry.end]);
    }

    [GeneratedRegex("^  (?<name>[a-z0-9-]+):\\s*$", Lines)]
    private static partial Regex ServiceKey();

    // A Section__Key entry of a service's environment; the merge key and the runtime's own names have no `__`.
    [GeneratedRegex("""^ {6}(?<key>[\w.-]+__[\w.-]+): "(?<value>[^"]*)"\s*$""", Lines)]
    private static partial Regex Entry();

    [GeneratedRegex(@"^\s*#")]
    private static partial Regex Comment();

    [GeneratedRegex("""^x-trace-sampling: &trace-sampling\r?\n(?:  \S.*\r?\n)+""", Lines)]
    private static partial Regex Sampling();
}
