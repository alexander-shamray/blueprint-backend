using System.Data;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Options;
using Payments.Infrastructure.Reconciliation;

namespace Payments.Infrastructure.Observability;

/// <summary><see cref="IRefundStats"/> over one aggregate query, bounded by a command timeout.</summary>
/// <remarks>It throws, and <see cref="ReconciliationMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class RefundStats(
    IDbConnectionFactory connections,
    IOptions<ReconciliationOptions> options,
    TimeProvider clock) : IRefundStats
{
    /// <summary>Bounds the statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // By the refund's row alone, so one whose payment owes no check is counted too (ADR-260). The status is a
    // literal, as IX_Refunds_Accepted's filter is; VoidedAt is when the refund was asked for (ADR-258).
    private const string OverdueSql =
        """
        SELECT COUNT(*)
        FROM payments.Refunds
        WHERE Status = 'Accepted'
            AND VoidedAt < @RequestedBefore;
        """;

    public int OverdueCount()
    {
        using IDbConnection connection = connections.Create();

        return connection.ExecuteScalar<int>(
            OverdueSql,
            new { RequestedBefore = clock.GetUtcNow() - options.Value.RefundOverdueAge },
            commandTimeout: CommandTimeoutSeconds);
    }
}
