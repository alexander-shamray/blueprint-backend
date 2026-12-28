using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Common.Infrastructure.Switching;

/// <summary>Logs the names switched off whenever they change, and any that nothing declares (ADR-113).</summary>
/// <remarks>A hosted service, so a host with no bus reports too. The logger is optional, as
/// <see cref="ReceiveEndpointSwitch"/>'s is.</remarks>
internal sealed class OperatorSwitchReporter(OperatorSwitches switches, ILogger<OperatorSwitchReporter>? log = null)
    : IHostedService, IDisposable
{
    private static readonly Action<ILogger, string, Exception?> Undeclared =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1, nameof(Undeclared)),
            "The operator switch names {Name}, which no receive endpoint or worker declares; nothing is switched.");

    private static readonly Action<ILogger, string, Exception?> Changed =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(2, nameof(Changed)),
            "The operator switches now off: [{Names}]. A loop named here skips its pass on each tick.");

    private static readonly Action<ILogger, Exception?> ReportFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(3, nameof(ReportFailed)),
            "The operator switch could not log the names now off.");

    private readonly ILogger _log = log ?? NullLogger<OperatorSwitchReporter>.Instance;
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = switches.OnChange(Report);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _subscription?.Dispose();

    // Called by the configuration's reload, whose other listeners a throw here would skip.
    private void Report()
    {
        try
        {
            Changed(_log, string.Join(", ", switches.Off), null);

            foreach (string name in switches.Undeclared)
                Undeclared(_log, name, null);
        }
        catch (Exception ex)
        {
            ReportFailed(_log, ex);
        }
    }
}
