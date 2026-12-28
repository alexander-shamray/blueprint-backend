using System.Data;
using Common.Application;
using Dapper;

namespace Ordering.Application.Orders.GetSagaState;

/// <summary>§9.6's saga instance for one order, read where the saga keeps it, for the staff who compare it.</summary>
/// <remarks>
/// No row is one answer for two facts: a finalised saga deletes its instance, and an order the saga never saw has
/// none (§9.6, <c>SetCompletedWhenFinalized</c>).
/// </remarks>
public sealed class GetSagaStateHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetSagaStateQuery, SagaStateView?>
{
    private const string Sql =
        """
        SELECT s.OrderId,
               s.CurrentState,
               s.StartedAt,
               s.StateEnteredAt,
               s.CancelReason,
               s.PaymentVerdictOutstanding,
               s.StockReleaseSettled,
               s.CancellationObserved,
               s.PriceCheckPending
        FROM ordering.OrderFulfilmentStates s
        WHERE s.CorrelationId = @OrderId;
        """;

    public async Task<SagaStateView?> HandleAsync(GetSagaStateQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        Row? row = await connection.QuerySingleOrDefaultAsync<Row>(
            new CommandDefinition(Sql, new { query.OrderId }, cancellationToken: ct));

        return row is null
            ? null
            : new SagaStateView(
                row.OrderId,
                row.CurrentState,
                row.StartedAt,
                row.StateEnteredAt,
                OrderFulfilmentProcess.WaitsFor(
                    row.CurrentState,
                    row.PaymentVerdictOutstanding,
                    row.StockReleaseSettled,
                    row.CancellationObserved,
                    row.PriceCheckPending),
                row.CancelReason);
    }

    private sealed record Row(
        Guid OrderId,
        string CurrentState,
        DateTimeOffset StartedAt,
        DateTimeOffset? StateEnteredAt,
        string? CancelReason,
        bool PaymentVerdictOutstanding,
        bool StockReleaseSettled,
        bool CancellationObserved,
        bool PriceCheckPending);
}
