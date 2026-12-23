using System.Data;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Options;
using Payments.Infrastructure.Reconciliation;

namespace Payments.Infrastructure.Observability;

/// <summary><see cref="IOverdueStats"/> over one aggregate query each, bounded by a command timeout.</summary>
/// <remarks>It throws, and <see cref="ReconciliationMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class OverdueStats(
    IDbConnectionFactory connections,
    IOptions<ReconciliationOptions> options,
    TimeProvider clock) : IOverdueStats
{
    /// <summary>Bounds the statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // By the refund's row alone, so one whose payment owes no check is counted too (ADR-260). The status is a
    // literal, as IX_Refunds_Accepted's filter is; VoidedAt is when the refund was asked for (ADR-258).
    private const string RefundSql =
        """
        SELECT COUNT(*)
        FROM payments.Refunds
        WHERE Status = 'Accepted'
            AND VoidedAt < @Before;
        """;

    // ADR-281: from the opening, the one instant Payments has for every such payment. A reported refusal has its
    // review, and a payment whose order was cancelled, or whose proposal closed, keeps the status and owes nothing
    // (ADR-271, ADR-372). The status and the null are literals, as IX_PaymentIntents_OnDelivery's filter is.
    private const string CollectionSql =
        """
        SELECT COUNT(*)
        FROM payments.PaymentIntents i
        WHERE i.Status = N'OnDelivery'
            AND i.CaptureFailedAt IS NULL
            AND i.CreatedAt < @Before
            AND NOT EXISTS (
                SELECT 1
                FROM payments.PaymentOrders o
                WHERE o.OrderId = i.OrderId
                    AND o.CancelledAt IS NOT NULL)
            AND NOT EXISTS (
                SELECT 1
                FROM payments.PaymentSupplements s
                WHERE s.OrderId = i.OrderId
                    AND s.Sequence = i.Sequence
                    AND s.ClosedAt IS NOT NULL);
        """;

    public int RefundCount() => Count(RefundSql, options.Value.RefundOverdueAge);

    public int CollectionCount() => Count(CollectionSql, options.Value.CollectionOverdueAge);

    private int Count(string sql, TimeSpan age)
    {
        using IDbConnection connection = connections.Create();

        return connection.ExecuteScalar<int>(
            sql,
            new { Before = clock.GetUtcNow() - age },
            commandTimeout: CommandTimeoutSeconds);
    }
}
