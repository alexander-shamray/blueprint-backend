using WireMock.Server;
using WireMock.Settings;

namespace Payments.Conformance.Tests.Protocol;

/// <summary>The simulator a run with no address starts, over Compose's mappings (ADR-259).</summary>
public sealed partial class ChannelFixture
{
    private WireMockServer? _simulator;

    partial void StartSimulator(ref Uri? address)
    {
        _simulator = WireMockServer.Start(
            new WireMockServerSettings { Urls = ["http://127.0.0.1:0"], StartAdminInterface = true });
        _simulator.ReadStaticMappings(Mappings());

        address = new Uri(_simulator.Urls[0] + "/");
    }

    partial void StopSimulator() => _simulator?.Stop();

    // Where Compose mounts them from (§14.1), found from the solution above the test's own output.
    private static string Mappings()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            string mappings = Path.Combine(directory.FullName, "deploy", "compose", "psp-simulator", "mappings");
            if (File.Exists(Path.Combine(directory.FullName, "Platform.slnx")) && Directory.Exists(mappings))
                return mappings;
        }

        throw new ConformanceException(
            $"{ConformanceSettings.BaseAddressKey} is not set, and no repository holding the simulator's mappings " +
            $"is above {AppContext.BaseDirectory}: outside the repository the suite is given a channel.");
    }
}
