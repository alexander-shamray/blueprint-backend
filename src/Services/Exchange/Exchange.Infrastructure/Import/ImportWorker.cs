using Common.Infrastructure.Switching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Exchange.Infrastructure.Import;

/// <summary>Runs an <see cref="ImportCycle"/> at every tick; the flows say themselves which of them is due.</summary>
internal sealed class ImportWorker(
    IServiceScopeFactory scopes,
    ILogger<ImportWorker> log,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; this host registers none, so here nothing does.</summary>
    public const string Name = "import-worker";

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(PassFailed)),
            "An import cycle failed; retrying next pass.");

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => TimeSpan.FromSeconds(10);

    protected override Task RunPassAsync(CancellationToken stoppingToken) => RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One pass, which tests drive rather than race a timer (§12.4).</summary>
    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ImportCycle>().RunAsync(ct);
    }
}
