using System.Data;
using Common.Application;
using Dapper;

namespace Exchange.Application.Sales.GetDocuments;

/// <summary>§6.5's read side over the documents, by the keyset its index holds.</summary>
public sealed class GetRefusedDocumentsHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetRefusedDocumentsQuery, CursorPage<RefusedDocumentDto>>
{
    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 200;

    private const string Columns =
        """
        SELECT TOP (@Take)
            DocumentId = d.DocumentId,
            OrderId    = d.OrderId,
            LocationId = d.LocationId,
            Number     = d.Number,
            Accepted   = CAST(CASE WHEN d.State = N'Accepted' THEN 1 ELSE 0 END AS bit),
            Reason     = d.RefusalReason,
            Message    = d.RefusalMessage,
            WrittenAt  = d.WrittenAt
        FROM exchange.SaleDocuments d
        WHERE d.RefusalReason IS NOT NULL
            AND d.State IN (N'Refused', N'Accepted')
        """;

    private const string Order =
        """

        ORDER BY d.WrittenAt, d.DocumentId;
        """;

    // A cursor's page has a statement of its own, so the seek reaches the cursor (ADR-179).
    internal const string FirstSql = Columns + Order;

    internal const string AfterSql =
        Columns +
        """

            AND (d.WrittenAt > @AfterWrittenAt
                OR (d.WrittenAt = @AfterWrittenAt AND d.DocumentId > @AfterId))
        """ +
        Order;

    public async Task<CursorPage<RefusedDocumentDto>> HandleAsync(GetRefusedDocumentsQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        (DateTimeOffset SortKey, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        List<RefusedDocumentDto> rows = (await connection.QueryAsync<RefusedDocumentDto>(
            new CommandDefinition(
                after is null ? FirstSql : AfterSql,
                new { Take = limit + 1, AfterWrittenAt = after?.SortKey, AfterId = after?.Id },
                cancellationToken: ct))).AsList();

        // One extra row says whether a next page exists, without a COUNT(*).
        bool hasMore = rows.Count > limit;
        List<RefusedDocumentDto> items = hasMore ? rows.GetRange(0, limit) : rows;
        string? next = hasMore ? Cursor.Encode(items[^1].WrittenAt, items[^1].DocumentId) : null;

        return new CursorPage<RefusedDocumentDto>(items, next);
    }
}
