using Xunit;

namespace Notifications.Conformance.Tests.Protocol;

/// <summary>
/// The provider the environment names, or with none the simulator, started here over its own mappings (ADR-270).
/// The simulator needs no daemon, and a run that can reach neither fails; it is never skipped.
/// </summary>
public sealed partial class ProviderFixture : IAsyncLifetime
{
    private HttpClient? _toProvider;

    public Target Target { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        ConformanceSettings settings = ConformanceSettings.Read(Environment.GetEnvironmentVariable);
        Profile profile = Profile.Load(settings.ProfilePath);

        Uri? started = settings.BaseAddress;
        if (started is null)
            StartSimulator(ref started);
        Uri address = started ?? throw new ConformanceException(
            $"{ConformanceSettings.BaseAddressKey} is not set: outside the repository the suite is given a provider.");
        _toProvider = ProviderClient.Http(address);

        // Once a run, where a reader of the result sees it without opening a test (ADR-259).
        foreach ((string name, string reason) in profile.Excused)
            await Console.Error.WriteLineAsync($"conformance: {address} is excused {name}: {reason}");

        Target = new Target(
            new ProviderClient(_toProvider, settings.ApiKey),
            profile,
            line => TestContext.Current.TestOutputHelper?.WriteLine(line));
    }

    public ValueTask DisposeAsync()
    {
        _toProvider?.Dispose();
        StopSimulator();

        return ValueTask.CompletedTask;
    }

    // Both are the repository's alone, in ProviderFixture.Simulator.cs, which the image leaves out (ADR-262).
    partial void StartSimulator(ref Uri? address);

    partial void StopSimulator();
}
