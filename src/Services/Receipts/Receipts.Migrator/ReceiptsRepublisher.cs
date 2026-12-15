using Microsoft.Extensions.Logging;

namespace Receipts.Migrator;

/// <summary>ADR-090's republish, which this service does not run: no consumer keeps a copy of what it publishes.
/// </summary>
public sealed class ReceiptsRepublisher(ILogger<ReceiptsRepublisher> logger)
{
    private static readonly Action<ILogger, Exception?> NothingToRepublish =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(NothingToRepublish)),
            "Receipts has nothing to republish. The job exits non-zero.");

    public Task<int> RunAsync(CancellationToken ct)
    {
        NothingToRepublish(logger, null);
        return Task.FromResult(1);
    }
}
