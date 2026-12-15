using Microsoft.Extensions.Logging;

namespace Receipts.Migrator;

/// <summary>§14.3's development seed, which holds no rows: an order's record is made from its events alone.</summary>
public sealed class ReceiptsSeeder(ILogger<ReceiptsSeeder> logger)
{
    private static readonly Action<ILogger, Exception?> NothingToSeed =
        LoggerMessage.Define(
            LogLevel.Information,
            new EventId(1, nameof(NothingToSeed)),
            "Receipts has no seed rows; the gate is open and nothing was written.");

    public Task SeedAsync(CancellationToken ct)
    {
        NothingToSeed(logger, null);
        return Task.CompletedTask;
    }
}
