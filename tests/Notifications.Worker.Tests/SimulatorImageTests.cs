using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>
/// The simulators Compose runs and the servers the adapters' tests load are one engine at one version (§14.1), so a
/// mapping that passes here loads there.
/// </summary>
public sealed partial class SimulatorImageTests
{
    [Fact]
    public void Each_simulator_s_image_tag_is_the_WireMock_Net_pin()
    {
        string root = RepositoryRoot.Locate();

        string? pin = XDocument
            .Load(Path.Combine(root, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .SingleOrDefault(e => (string?)e.Attribute("Include") == "WireMock.Net")
            ?.Attribute("Version")?.Value;

        MatchCollection images = SimulatorImage().Matches(Units(root));

        pin.ShouldNotBeNullOrWhiteSpace();
        images.Count.ShouldBe(2, "the push simulator and the SMS one");
        images.ShouldAllBe(image => image.Groups["tag"].Value == pin);
    }

    [Theory]
    [InlineData("push-simulator")]
    [InlineData("sms-simulator")]
    public void A_simulator_publishes_to_loopback_alone(string simulator)
    {
        Match block = SimulatorBlock()
            .Matches(Units(RepositoryRoot.Locate()))
            .Single(m => m.Groups["name"].Value == simulator);

        block.Groups["ports"].Value.Split(',').ShouldAllBe(p => p.Trim().StartsWith("\"127.0.0.1:"));
    }

    /// <summary>Notifications' unit and the baseline, which holds the SMS simulator Keycloak sends through too.</summary>
    private static string Units(string root) =>
        File.ReadAllText(Path.Combine(root, "deploy", "compose", "services", "notifications.yml"))
        + File.ReadAllText(Path.Combine(root, "deploy", "compose", "infrastructure.yml"));

    [GeneratedRegex(@"^\s*image:\s*sheyenrath/wiremock\.net:(?<tag>\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex SimulatorImage();

    [GeneratedRegex(
        @"^  (?<name>\w+-simulator):\r?\n(?:    .*\r?\n)*?    ports: \[(?<ports>[^\]]*)\]",
        RegexOptions.Multiline)]
    private static partial Regex SimulatorBlock();
}
