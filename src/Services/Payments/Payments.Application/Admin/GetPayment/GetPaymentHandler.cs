using System.Data;
using Common.Application;
using Dapper;
using Payments.Domain.Refunds;

namespace Payments.Application.Admin.GetPayment;

/// <summary>§6.5's read side over the write tables: what Payments holds for one order.</summary>
/// <remarks>
/// Every writer locks or stamps the record first, through <see cref="Orders.IPaymentOrderStore"/>, so
/// a missing record is the only <c>null</c>. ADR-258, ADR-372: refunds are several, and payments may be.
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
            Attempt         = o.Attempt
        FROM payments.PaymentOrders o
        WHERE o.OrderId = @OrderId;

        -- An attempt is stored as sequence 1 - n, and answered as sequence zero with its number.
        SELECT
            Sequence        = CASE WHEN i.Sequence < 0 THEN 0 ELSE i.Sequence END,
            Attempt         = CASE WHEN i.Sequence < 0 THEN 1 - i.Sequence ELSE 1 END,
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
        FROM payments.PaymentIntents i
        WHERE i.OrderId = @OrderId
        ORDER BY i.Sequence;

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
            FailureReason = r.FailureReason,
            Sequence      = CASE WHEN r.Sequence < 0 THEN 0 ELSE r.Sequence END,
            Attempt       = CASE WHEN r.Sequence < 0 THEN 1 - r.Sequence ELSE 1 END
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

        OrderRow? order = await batch.ReadSingleOrDefaultAsync<OrderRow>();

        if (order is null)
            return null;

        IntentView[] payments = [.. (await batch.ReadAsync<IntentRow>()).Select(View)];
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

        return new PaymentView(
            order.OrderId,
            new OrderView(order.PlacedAt, order.CancelledAt),
            payments.FirstOrDefault(i => i.Sequence == 0 && i.Attempt == order.Attempt),
            refunds,
            [.. payments.Where(i => i.Sequence > 0)],
            [.. payments.Where(i => i.Sequence == 0 && i.Attempt != order.Attempt).OrderBy(i => i.Attempt)]);
    }

    private static IntentView View(IntentRow row) => new(
        row.Status,
        row.Reference,
        row.Amount,
        // char(3) pads a shorter code.
        row.Currency.Trim(),
        row.DeclineReason,
        row.CreatedAt,
        row.ActionKind,
        row.ActionExpiresAt,
        row.PaidAfterAt,
        row.ReturnedAt,
        row.CapturedAmount,
        row.CapturedAt,
        row.CaptureFailedAt,
        row.CaptureFailure,
        row.Sequence,
        row.Attempt);

    private sealed record LineRow(Guid RefundId, Guid LineId, decimal Quantity, decimal Amount);

    private sealed record OrderRow(Guid OrderId, DateTimeOffset? PlacedAt, DateTimeOffset? CancelledAt, int Attempt);

    private sealed record IntentRow(
        int Sequence,
        int Attempt,
        string Status,
        string? Reference,
        decimal Amount,
        string Currency,
        string? DeclineReason,
        DateTimeOffset CreatedAt,
        string? ActionKind,
        DateTimeOffset? ActionExpiresAt,
        DateTimeOffset? PaidAfterAt,
        DateTimeOffset? ReturnedAt,
        decimal? CapturedAmount,
        DateTimeOffset? CapturedAt,
        DateTimeOffset? CaptureFailedAt,
        string? CaptureFailure);
}
