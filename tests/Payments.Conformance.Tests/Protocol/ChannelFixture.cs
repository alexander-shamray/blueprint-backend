using PspSimulator;
using Xunit;

namespace Payments.Conformance.Tests.Protocol;

/// <summary>
/// The channel the environment names, or with none the simulator, started here over its own mappings
/// (ADR-259). The simulator needs no daemon, and a run that can reach neither fails; it is never skipped.
/// </summary>
public sealed partial class ChannelFixture : IAsyncLifetime
{
    private HttpClient? _toChannel;
    private HttpClient? _toListener;
    private NotificationListener? _listener;

    public Target Target { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        ConformanceSettings settings = ConformanceSettings.Read(Environment.GetEnvironmentVariable);
        Profile profile = Profile.Load(settings.ProfilePath);

        Uri? started = settings.BaseAddress;
        if (started is null)
            StartSimulator(ref started);
        Uri address = started ?? throw new ConformanceException(
            $"{ConformanceSettings.BaseAddressKey} is not set: outside the repository the suite is given a channel.");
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
        StopSimulator();
    }

    // Both are the repository's alone, in ChannelFixture.Simulator.cs, which the image leaves out (ADR-262).
    partial void StartSimulator(ref Uri? address);

    partial void StopSimulator();
}

/// <summary>One channel, one check at a time: the listener tells whose notification is whose by their order.</summary>
[CollectionDefinition(nameof(ChannelCollection), DisableParallelization = true)]
public sealed class ChannelCollection : ICollectionFixture<ChannelFixture>;
