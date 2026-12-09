using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetOwnProducts;

/// <summary>
/// §6.5's read side over the write tables, narrowed to the caller's own rows by the seller index, withdrawn ones
/// included, with the listing's newest-first keyset seek (ADR-074).
/// </summary>
public sealed class GetOwnProductsHandler(IDbConnectionFactory connections, ICurrentUser currentUser)
    : IQueryHandler<GetOwnProductsQuery, CursorPage<OwnProductDto>>
{
    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 100;

    // The level is cast, so the row's constructor still matches once its column is a decimal (ADR-282).
    private const string Columns =
        """
        SELECT TOP (@Take)
            ProductId           = p.Id,
            Name                = p.Name,
            ThumbnailUrl        = p.ThumbnailUrl,
            Amount              = p.PriceAmount,
            Currency            = p.PriceCurrency,
            PublishedAt         = p.PublishedAt,
            WithdrawnAt         = p.WithdrawnAt,
            Status              = p.Status,
            SuspendedBySource   = p.SuspendedBySource,
            SuspendedByOperator = p.SuspendedByOperator,
            QuantityAvailable   = CAST(s.QuantityAvailable AS int)
        FROM catalog.Products p
        LEFT JOIN catalog.StockLevels s
            ON s.ProductId = p.Id
        WHERE p.SellerId = @SellerId
        """;

    private const string Order =
        """

        ORDER BY p.PublishedAt DESC, p.Id DESC;
        """;

    // A cursor's page has a statement of its own, so the seek reaches the cursor rather than the seller's newest row
    // (ADR-179).
    internal const string FirstSql = Columns + Order;

    internal const string AfterSql =
        Columns +
        """

            AND (p.PublishedAt < @AfterPublishedAt
                OR (p.PublishedAt = @AfterPublishedAt AND p.Id < @AfterId))
        """ +
        Order;

    public async Task<CursorPage<OwnProductDto>> HandleAsync(GetOwnProductsQuery query, CancellationToken ct)
    {
        // A subject that is not a GUID sells nothing, so its list is empty (§11.4).
        if (!currentUser.TryGetId(out Guid seller))
            return new CursorPage<OwnProductDto>([], null);

        int limit = Math.Clamp(query.Limit, 1, MaxLimit);

        // Any cursor this read did not mint, the listing's included, is unreadable here and so the first page.
        (DateTimeOffset SortKey, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        List<OwnProductDto> rows = (await connection.QueryAsync<OwnProductDto>(
            new CommandDefinition(
                after is null ? FirstSql : AfterSql,
                new
                {
                    Take = limit + 1,
                    SellerId = seller,
                    AfterPublishedAt = after?.SortKey,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        // One extra row says whether a next page exists, without a COUNT(*).
        bool hasMore = rows.Count > limit;
        List<OwnProductDto> items = hasMore ? rows.GetRange(0, limit) : rows;
        string? next = hasMore && items.Count > 0 ? Cursor.Encode(items[^1].PublishedAt, items[^1].ProductId) : null;

        return new CursorPage<OwnProductDto>(items, next);
    }
}
