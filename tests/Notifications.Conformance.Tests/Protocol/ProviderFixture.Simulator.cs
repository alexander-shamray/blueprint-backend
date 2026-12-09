using WireMock.Server;
using WireMock.Settings;

namespace Notifications.Conformance.Tests.Protocol;

/// <summary>The simulator a run with no address starts, over Compose's mappings (ADR-270).</summary>
public sealed partial class ProviderFixture
{
    private WireMockServer? _simulator;

    /// <summary>The repository above the test's own output, for its mappings and its protocol documents.</summary>
    internal static string Repository()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Platform.slnx")))
                return directory.FullName;
        }

        throw new ConformanceException(
            $"{ConformanceSettings.BaseAddressKey} is not set and no repository is above {AppContext.BaseDirectory}: " +
            "outside the repository the suite is given a provider.");
    }

    partial void StartSimulator(ref Uri? address)
    {
        // Where Compose mounts them from (§14.1).
        string mappings = Path.Combine(Repository(), "deploy", "compose", "sms-simulator", "mappings");

        _simulator = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
        _simulator.ReadStaticMappings(mappings);

        address = new Uri(_simulator.Urls[0] + "/");
    }

    partial void StopSimulator() => _simulator?.Stop();
}
