using System.Data;
using Common.Application;
using Dapper;

namespace Ordering.Application.Orders.Packing.GetPackingQueue;

/// <summary>The packing queue, read from the orders themselves, since a claim must be seen as soon as it is taken.
/// </summary>
public sealed class GetPackingQueueHandler(
    IDbConnectionFactory connections,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : IQueryHandler<GetPackingQueueQuery, CursorPage<PackingQueueOrder>>
{
    public const int DefaultLimit = 50;

    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 200;

    // The status is a literal, as IX_Orders_PackingQueue's filter is, which a parameter would not match.
    private const string FirstPage =
        $"""
        SELECT TOP (@Take)
            OrderId   = o.Id,
            PlacedAt  = o.PlacedAt,
            LineCount = (
                SELECT COUNT(*)
                FROM ordering.OrderLines l
                WHERE l.OrderId = o.Id),
            ProposalOpen = CAST(
                CASE
                    WHEN EXISTS (
                        SELECT 1
                        FROM ordering.OrderAmendmentProposals p
                        WHERE p.OrderId = o.Id
                            AND p.State IN (N'Open', N'AwaitingPayment'))
                    THEN 1
                    ELSE 0
                END AS bit),
        {PackingClaimColumns.Select}
        FROM ordering.Orders o
        WHERE o.Status = N'Confirmed'
        """;

    private const string AfterCursor =
        """

            AND o.PlacedAt >= @AfterPlacedAt
            AND (o.PlacedAt > @AfterPlacedAt OR o.Id > @AfterId)
        """;

    private const string Oldest =
        """

        ORDER BY o.PlacedAt, o.Id;
        """;

    public async Task<CursorPage<PackingQueueOrder>> HandleAsync(GetPackingQueueQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        (DateTimeOffset PlacedAt, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        // One extra row says whether a next page exists, without a COUNT(*).
        List<Row> rows = (await connection.QueryAsync<Row>(
            new CommandDefinition(
                Sql(after is not null),
                new
                {
                    Take = limit + 1,
                    Caller = currentUser.TryGetId(out Guid caller) ? caller : (Guid?)null,
                    ClaimedAfter = clock.GetUtcNow() - fulfilment.ClaimTimeout,
                    AfterPlacedAt = after?.PlacedAt,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        bool hasMore = rows.Count > limit;
        PackingQueueOrder[] items =
        [
            .. rows.Take(limit).Select(r => new PackingQueueOrder(
                r.OrderId,
                r.PlacedAt,
                r.LineCount,
                r.ClaimedBy,
                r.ClaimedAt + fulfilment.ClaimTimeout,
                r.ProposalOpen))
        ];

        return new CursorPage<PackingQueueOrder>(
            items,
            hasMore ? Cursor.Encode(items[^1].PlacedAt, items[^1].OrderId) : null);
    }

    internal static string Sql(bool afterCursor) => FirstPage + (afterCursor ? AfterCursor : "") + Oldest;

    private sealed record Row
    {
        public Guid OrderId { get; init; }

        public DateTimeOffset PlacedAt { get; init; }

        public int LineCount { get; init; }

        public bool ProposalOpen { get; init; }

        public string? ClaimedBy { get; init; }

        public DateTimeOffset? ClaimedAt { get; init; }
    }
}
