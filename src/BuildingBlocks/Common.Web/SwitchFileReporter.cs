using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Common.Web;

/// <summary>Logs a switch file that could not be read again, which its configuration source has no logger to
/// do (§13.5).</summary>
internal sealed class SwitchFileReporter(IConfiguration configuration, ILogger<SwitchFileReporter> log)
    : IHostedService, IDisposable
{
    private static readonly Action<ILogger, string, Exception?> Unread =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(Unread)),
            "A switch file was not applied: {Failure}");

    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = ChangeToken.OnChange(configuration.GetReloadToken, Report);

        // A reload between the first read and this start raised its token with nobody listening.
        Report();

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _subscription?.Dispose();

    private void Report()
    {
        foreach (string failure in SwitchFile.TakeFailures(configuration))
            Unread(log, failure, null);
    }
}
