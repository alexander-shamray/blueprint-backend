using System.Data;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Options;
using Receipts.Infrastructure.Fiscal;

namespace Receipts.Infrastructure.Observability;

/// <summary><see cref="IReceiptStats"/> over one aggregate query, bounded by a command timeout.</summary>
/// <remarks>It throws, and <see cref="ReceiptMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class ReceiptStats(
    IDbConnectionFactory connections,
    IOptions<FiscalOptions> options,
    TimeProvider clock) : IReceiptStats
{
    /// <summary>Bounds the statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // Every pending row, a refund's that waits for its sale's among them: nothing else reports that one. The state is
    // a literal, as IX_Receipts_NextAttemptAt's filter is.
    private const string OverdueSql =
        """
        SELECT COUNT(*)
        FROM receipts.Receipts
        WHERE State = N'Pending'
            AND DueAt < @Before;
        """;

    public int OverdueCount()
    {
        using IDbConnection connection = connections.Create();

        return connection.ExecuteScalar<int>(
            OverdueSql,
            new { Before = clock.GetUtcNow() - options.Value.OverdueAge },
            commandTimeout: CommandTimeoutSeconds);
    }
}
