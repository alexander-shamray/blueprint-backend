using Common.Infrastructure.Switching;
using Microsoft.Extensions.Logging;

namespace Exchange.Infrastructure.Export;

/// <summary>Runs an <see cref="ExportCycle"/> at every tick, and again at once while the source answers.</summary>
internal sealed class ExportWorker(
    ExportCycle cycle,
    ILogger<ExportWorker> log,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; this host registers none, so here nothing does.</summary>
    public const string Name = "export-worker";

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(PassFailed)),
            "An export pass failed; retrying next pass.");

    private bool _filled;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => TimeSpan.FromSeconds(5);

    protected override bool PassFilled => _filled;

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        _filled = false;
        _filled = await cycle.RunAsync(stoppingToken);
    }

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);
}
