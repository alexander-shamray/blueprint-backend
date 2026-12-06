using PspSimulator;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Conformance.Tests.Protocol;

/// <summary>
/// The channel the environment names, or with none the simulator, started here over its own mappings
/// (ADR-259). The simulator needs no daemon, and a run that can reach neither fails; it is never skipped.
/// </summary>
public sealed class ChannelFixture : IAsyncLifetime
{
    private WireMockServer? _simulator;
    private HttpClient? _toChannel;
    private HttpClient? _toListener;
    private NotificationListener? _listener;

    public Target Target { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        ConformanceSettings settings = ConformanceSettings.Read(Environment.GetEnvironmentVariable);
        Profile profile = Profile.Load(settings.ProfilePath);

        Uri address = settings.BaseAddress ?? StartSimulator();
        _toChannel = new HttpClient { BaseAddress = address };
        _listener = await NotificationListener.StartAsync(settings.Listen, settings.Channel, settings.Secret);
        _toListener = new HttpClient { BaseAddress = _listener.Address };

        IProviderDriver driver = settings.Driver == ConformanceSettings.SimulatorDriver
            ? new SimulatorDriver(new ProviderSide(_toChannel, _toListener, settings.Channel, settings.Secret))
            : new UndrivenProvider();

        // Once a run, where a reader of the result sees it without opening a test (ADR-259).
        foreach ((string name, string reason) in profile.Excused)
            await Console.Error.WriteLineAsync($"conformance: {address} is excused {name}: {reason}");

        Target = new Target(
            new ChannelClient(_toChannel, settings.ApiKey, profile.Currency),
            _listener,
            driver,
            profile,
            settings.Wait,
            line => TestContext.Current.TestOutputHelper?.WriteLine(line));
    }

    public async ValueTask DisposeAsync()
    {
        _toChannel?.Dispose();
        _toListener?.Dispose();
        if (_listener is not null)
            await _listener.DisposeAsync();
        _simulator?.Stop();
    }

    private Uri StartSimulator()
    {
        _simulator = WireMockServer.Start(
            new WireMockServerSettings { Urls = ["http://127.0.0.1:0"], StartAdminInterface = true });
        _simulator.ReadStaticMappings(Mappings());

        return new Uri(_simulator.Urls[0] + "/");
    }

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

/// <summary>One channel, one check at a time: the listener tells whose notification is whose by their order.</summary>
[CollectionDefinition(nameof(ChannelCollection), DisableParallelization = true)]
public sealed class ChannelCollection : ICollectionFixture<ChannelFixture>;
