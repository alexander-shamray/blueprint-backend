using System.Data;
using Common.Application;
using Dapper;

namespace Receipts.Application.Orders.GetReceipts;

/// <summary>§6.5's read of an order's receipts (ADR-366).</summary>
/// <remarks>Ownership is the statement's, so another customer's order and one that does not exist are one answer
/// (§11.4).</remarks>
public sealed class GetReceiptsHandler(IDbConnectionFactory connections, ICurrentUser user)
    : IQueryHandler<GetReceiptsQuery, OrderReceiptsView?>
{
    // The empty id is what an erasure leaves, and it is nobody's subject.
    private const string Sql =
        """
        SELECT
            r.ReceiptId,
            Kind          = LOWER(r.Kind),
            State         = LOWER(r.State),
            r.RefundId,
            r.Amount,
            r.Currency,
            r.DueAt,
            r.IssuedAt,
            r.FiscalReference,
            r.VerificationUrl,
            r.VerificationCode,
            RefusalReason = CASE WHEN @AnyCustomer = 1 THEN r.RefusalReason END
        FROM receipts.Orders o
        LEFT JOIN receipts.Receipts r
            ON r.OrderId = o.OrderId
        WHERE o.OrderId = @OrderId
            AND (@AnyCustomer = 1
                OR (o.CustomerId = @Subject AND o.CustomerId <> '00000000-0000-0000-0000-000000000000'))
        ORDER BY CASE WHEN r.RefundId IS NULL THEN 0 ELSE 1 END, r.DueAt, r.ReceiptId;
        """;

    public async Task<OrderReceiptsView?> HandleAsync(GetReceiptsQuery query, CancellationToken ct)
    {
        // A subject that is not a GUID owns no order, so it is the 404 every other case is, not a 500.
        Guid? subject = user.IsAuthenticated && user.TryGetId(out Guid id) ? id : null;
        if (subject is null && !query.AnyCustomer)
            return null;

        using IDbConnection connection = connections.Create();

        List<Row> rows = (await connection.QueryAsync<Row>(
            new CommandDefinition(
                Sql,
                new { query.OrderId, query.AnyCustomer, Subject = subject },
                cancellationToken: ct))).AsList();

        // No row is no such order for this caller; a row with no receipt is an order that owes none yet.
        return rows.Count == 0
            ? null
            : new OrderReceiptsView(query.OrderId, [.. rows.Where(r => r.ReceiptId is not null).Select(ToView)]);
    }

    private static ReceiptView ToView(Row r) =>
        new(
            r.ReceiptId!.Value,
            r.Kind!,
            r.State!,
            r.RefundId,
            r.Amount!.Value,
            r.Currency!,
            r.DueAt!.Value,
            r.IssuedAt,
            r.FiscalReference,
            r.VerificationUrl,
            r.VerificationCode,
            r.RefusalReason);

    /// <summary>The join's row, whose receipt is null as a whole or not at all.</summary>
    private sealed record Row
    {
        public Guid? ReceiptId { get; init; }

        public string? Kind { get; init; }

        public string? State { get; init; }

        public Guid? RefundId { get; init; }

        public decimal? Amount { get; init; }

        public string? Currency { get; init; }

        public DateTimeOffset? DueAt { get; init; }

        public DateTimeOffset? IssuedAt { get; init; }

        public string? FiscalReference { get; init; }

        public string? VerificationUrl { get; init; }

        public string? VerificationCode { get; init; }

        public string? RefusalReason { get; init; }
    }
}
