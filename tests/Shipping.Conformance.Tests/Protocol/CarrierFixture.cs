using Xunit;

namespace Shipping.Conformance.Tests.Protocol;

/// <summary>
/// The carrier the environment names, or with none the simulator, started here over its own mappings (ADR-275).
/// The simulator needs no daemon, and a run that can reach neither fails; it is never skipped.
/// </summary>
public sealed partial class CarrierFixture : IAsyncLifetime
{
    private HttpClient? _toCarrier;

    public Target Target { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        ConformanceSettings settings = ConformanceSettings.Read(Environment.GetEnvironmentVariable);
        Profile profile = Profile.Load(settings.ProfilePath);

        Uri? started = settings.BaseAddress;
        if (started is null)
            StartSimulator(ref started);
        Uri address = started ?? throw new ConformanceException(
            $"{ConformanceSettings.BaseAddressKey} is not set: outside the repository the suite is given a carrier.");
        _toCarrier = CarrierClient.Http(address);

        // The document's limit is a carrier's to meet. The simulator shares this process, so there a slow answer is
        // the machine's.
        if (settings.BaseAddress is null)
            _toCarrier.Timeout = Timeout.InfiniteTimeSpan;

        // Once a run, where a reader of the result sees it without opening a test (ADR-259).
        foreach ((string name, string reason) in profile.Excused)
            await Console.Error.WriteLineAsync($"conformance: {address} is excused {name}: {reason}");

        Target = new Target(
            new CarrierClient(_toCarrier, settings.ApiKey),
            profile,
            settings.Wait,
            TimeSpan.FromSeconds(1),
            line => TestContext.Current.TestOutputHelper?.WriteLine(line));
    }

    public ValueTask DisposeAsync()
    {
        _toCarrier?.Dispose();
        StopSimulator();

        return ValueTask.CompletedTask;
    }

    // Both are the repository's alone, in CarrierFixture.Simulator.cs, which the image leaves out (ADR-262).
    partial void StartSimulator(ref Uri? address);

    partial void StopSimulator();
}
