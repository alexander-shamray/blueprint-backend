using System.Data;
using Common.Application;
using Dapper;

namespace Exchange.Application.Journal.GetRefusals;

/// <summary>§6.5's read side over the journal, oldest first by the keyset its index holds.</summary>
public sealed class GetRefusalsHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetRefusalsQuery, CursorPage<RefusalDto>>
{
    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 200;

    // A flow with refusals has a row, since the page that refused them wrote both.
    private const string Columns =
        """
        SELECT TOP (@Take)
            RefusalId   = r.Id,
            Flow        = LOWER(f.Kind),
            LocationId  = f.LocationId,
            ExternalId  = r.Subject,
            Batch       = r.Batch,
            Reason      = r.Reason,
            Message     = r.Message,
            FirstSeenAt = r.FirstSeenAt,
            LastSeenAt  = r.LastSeenAt,
            Count       = r.SeenCount
        FROM exchange.Refusals r
        INNER JOIN exchange.ImportFlows f
            ON f.Id = r.Flow
        WHERE (@Kind IS NULL OR f.Kind = @Kind)
        """;

    private const string Order =
        """

        ORDER BY r.FirstSeenAt, r.Id;
        """;

    // A cursor's page has a statement of its own, so the seek reaches the cursor (ADR-179).
    internal const string FirstSql = Columns + Order;

    internal const string AfterSql =
        Columns +
        """

            AND (r.FirstSeenAt > @AfterFirstSeenAt
                OR (r.FirstSeenAt = @AfterFirstSeenAt AND r.Id > @AfterId))
        """ +
        Order;

    public async Task<CursorPage<RefusalDto>> HandleAsync(GetRefusalsQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        (DateTimeOffset SortKey, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        List<RefusalDto> rows = (await connection.QueryAsync<RefusalDto>(
            new CommandDefinition(
                after is null ? FirstSql : AfterSql,
                new
                {
                    Take = limit + 1,
                    Kind = query.Flow,
                    AfterFirstSeenAt = after?.SortKey,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        // One extra row says whether a next page exists, without a COUNT(*).
        bool hasMore = rows.Count > limit;
        List<RefusalDto> items = hasMore ? rows.GetRange(0, limit) : rows;
        string? next = hasMore ? Cursor.Encode(items[^1].FirstSeenAt, items[^1].RefusalId) : null;

        return new CursorPage<RefusalDto>(items, next);
    }
}
