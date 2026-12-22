using Microsoft.Extensions.Logging;

namespace Receipts.Migrator;

/// <summary>ADR-090's republish, which this service does not run: the one copy a consumer keeps is the
/// instant a buyer's order shows, and a replay of the outbox restores that (ADR-366).</summary>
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
