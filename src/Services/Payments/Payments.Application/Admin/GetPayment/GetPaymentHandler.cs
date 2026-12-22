using System.Data;
using Common.Application;
using Dapper;
using Payments.Domain.Refunds;

namespace Payments.Application.Admin.GetPayment;

/// <summary>§6.5's read side over the write tables: what Payments holds for one order.</summary>
/// <remarks>
/// Every writer locks or stamps the record first, through <see cref="Orders.IPaymentOrderStore"/>, so
/// <c>PaymentOrders</c> leads the join and a missing record is the only <c>null</c>. ADR-258: refunds are several.
/// </remarks>
public sealed class GetPaymentHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetPaymentQuery, PaymentView?>
{
    private const string Sql =
        """
        SELECT
            OrderId         = o.OrderId,
            PlacedAt        = o.PlacedAt,
            CancelledAt     = o.CancelledAt,
            Status          = i.Status,
            Reference       = i.Reference,
            Amount          = i.Amount,
            Currency        = i.Currency,
            DeclineReason   = i.DeclineReason,
            CreatedAt       = i.CreatedAt,
            ActionKind      = i.ActionKind,
            ActionExpiresAt = i.ActionExpiresAt,
            PaidAfterAt     = i.PaidAfterCancellationReportedAt,
            ReturnedAt      = i.PaidAfterCancellationReturnedAt,
            CapturedAmount  = i.CapturedAmount,
            CapturedAt      = i.CapturedAt,
            CaptureFailedAt = i.CaptureFailedAt,
            CaptureFailure  = i.CaptureFailureReason
        FROM payments.PaymentOrders o
        LEFT JOIN payments.PaymentIntents i
            ON i.OrderId = o.OrderId
        WHERE o.OrderId = @OrderId;

        -- The column is still named for the void it first held (ADR-258).
        SELECT
            RefundId      = r.RefundId,
            Kind          = r.Kind,
            Status        = r.Status,
            Amount        = r.Amount,
            Currency      = r.Currency,
            Reason        = r.Reason,
            Reference     = r.Reference,
            RequestedAt   = r.VoidedAt,
            SettledAt     = r.SettledAt,
            FailureReason = r.FailureReason
        FROM payments.Refunds r
        WHERE r.OrderId = @OrderId
        ORDER BY r.VoidedAt, r.RefundId;

        SELECT
            RefundId = l.RefundId,
            LineId   = l.LineId,
            Quantity = l.Quantity,
            Amount   = l.Amount
        FROM payments.RefundLines l
        INNER JOIN payments.Refunds r
            ON r.RefundId = l.RefundId
        WHERE r.OrderId = @OrderId
        ORDER BY l.RefundId, l.LineId;
        """;

    public async Task<PaymentView?> HandleAsync(GetPaymentQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        using SqlMapper.GridReader batch = await connection.QueryMultipleAsync(
            new CommandDefinition(Sql, new { query.OrderId }, cancellationToken: ct));

        Row? row = await batch.ReadSingleOrDefaultAsync<Row>();

        if (row is null)
            return null;

        IEnumerable<RefundView> held = await batch.ReadAsync<RefundView>();
        ILookup<Guid, RefundLine> lines = (await batch.ReadAsync<LineRow>())
            .ToLookup(l => l.RefundId, l => new RefundLine(l.LineId, l.Quantity, l.Amount));

        // char(3) pads a shorter code, here as on the intent.
        RefundView[] refunds =
        [
            .. held.Select(r => r with
            {
                Currency = r.Currency.Trim(),
                Lines = lines.Contains(r.RefundId) ? [.. lines[r.RefundId]] : null
            })
        ];

        // Status is NOT NULL in its table, so a null here is an absent row.
        IntentView? intent = row.Status is null
            ? null
            : new IntentView(
                row.Status,
                row.Reference,
                row.Amount!.Value,
                // char(3) pads a shorter code.
                row.Currency!.Trim(),
                row.DeclineReason,
                row.CreatedAt!.Value,
                row.ActionKind,
                row.ActionExpiresAt,
                row.PaidAfterAt,
                row.ReturnedAt,
                row.CapturedAmount,
                row.CapturedAt,
                row.CaptureFailedAt,
                row.CaptureFailure);

        return new PaymentView(row.OrderId, new OrderView(row.PlacedAt, row.CancelledAt), intent, refunds);
    }

    private sealed record LineRow(Guid RefundId, Guid LineId, decimal Quantity, decimal Amount);

    /// <summary>The join's flat shape, nullable because the join is outer.</summary>
    private sealed record Row(
        Guid OrderId,
        DateTimeOffset? PlacedAt,
        DateTimeOffset? CancelledAt,
        string? Status,
        string? Reference,
        decimal? Amount,
        string? Currency,
        string? DeclineReason,
        DateTimeOffset? CreatedAt,
        string? ActionKind,
        DateTimeOffset? ActionExpiresAt,
        DateTimeOffset? PaidAfterAt,
        DateTimeOffset? ReturnedAt,
        decimal? CapturedAmount,
        DateTimeOffset? CapturedAt,
        DateTimeOffset? CaptureFailedAt,
        string? CaptureFailure);
}
