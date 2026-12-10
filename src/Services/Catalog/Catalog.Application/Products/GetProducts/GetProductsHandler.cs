using System.Data;
using Catalog.Application.Products.GetProduct;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// §6.5's read side over the write tables with Inventory's projected level (§6.1, §3.2), a keyset seek per ordering
/// tied on <c>Id</c>, narrowed by ADR-306's search and ADR-298's category, with no withdrawn product or draft
/// (ADR-074, ADR-292); each row carries its price per kilogram or litre (ADR-295, ADR-298).
/// </summary>
public sealed class GetProductsHandler(IDbConnectionFactory connections, IProductSearch products)
    : IQueryHandler<GetProductsQuery, CursorPage<ProductSummaryDto>>
{
    /// <summary>The list's ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 100;

    private const string Columns =
        """
        SELECT TOP (@Take)
            ProductId         = p.Id,
            Name              = p.Name,
            ThumbnailUrl      = p.ThumbnailUrl,
            Amount            = p.PriceAmount,
            Currency          = p.PriceCurrency,
            PublishedAt       = p.PublishedAt,
            QuantityAvailable = s.QuantityAvailable,
            Unit              = p.Unit,
            NetContentAmount  = p.NetContentAmount,
            NetContentUnit    = p.NetContentUnit

        """;

    private const string Listed =
        """
        FROM catalog.Products p

        """;

    // The ids the search found drive the read (ADR-306), in the order Seeks fixes.
    private const string Matched =
        """
        FROM OPENJSON(@Matches) j
        INNER JOIN catalog.Products p
            ON p.Id = CAST(j.value AS uniqueidentifier)

        """;

    // Each id one seek on the key and only the rows found sorted, where TOP's row goal would walk an ordering's index
    // for a page of them, the whole table for a rare word.
    private const string Seeks =
        """

        OPTION (FORCE ORDER, LOOP JOIN)
        """;

    private const string Filters =
        """
        LEFT JOIN catalog.StockLevels s
            ON s.ProductId = p.Id
        WHERE p.WithdrawnAt IS NULL
            AND p.Status = 'Published'
        """;

    // The category and every one under it; Category.MaxLevels keeps the recursion inside SQL Server's default limit.
    private const string Subtree =
        """
        WITH Subtree AS
        (
            SELECT c.Id
            FROM catalog.Categories c
            WHERE c.Id = @Category
            UNION ALL
            SELECT c.Id
            FROM catalog.Categories c
            INNER JOIN Subtree t
                ON c.ParentId = t.Id
        )

        """;

    private const string InSubtree =
        """

            AND p.CategoryId IN (SELECT t.Id FROM Subtree t)
        """;

    private const string NewestSeek =
        """

            AND (p.PublishedAt < @AfterPublishedAt
                OR (p.PublishedAt = @AfterPublishedAt AND p.Id < @AfterId))
        """;

    // The comparison and the ORDER BY both run in the column's collation, so the seek agrees with the order.
    private const string NameSeek =
        """

            AND (p.Name > @AfterName
                OR (p.Name = @AfterName AND p.Id > @AfterId))
        """;

    private const string NewestOrder =
        """

        ORDER BY p.PublishedAt DESC, p.Id DESC
        """;

    private const string NameOrder =
        """

        ORDER BY p.Name ASC, p.Id ASC
        """;

    public async Task<CursorPage<ProductSummaryDto>> HandleAsync(GetProductsQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        string sort = query.Ordering;
        string? search = query.Search;

        // GetProductsValidator has refused a readable cursor minted under another query, so one read here is ours.
        ProductCursor? after = ProductCursor.Decode(query.Cursor);

        IReadOnlyCollection<Guid>? matches = search is null ? null : await products.FindAsync(search, ct);
        if (matches is { Count: 0 })
            return new CursorPage<ProductSummaryDto>([], null);

        using IDbConnection connection = connections.Create();

        // One extra row says whether a next page exists, without a COUNT(*).
        List<ProductSummaryDto> rows = (await connection.QueryAsync<ProductSummaryDto>(
            new CommandDefinition(
                Sql(sort, after is not null, query.Category is not null, matches is not null),
                new
                {
                    Take = limit + 1,
                    Matches = matches is null ? null : Json(matches),
                    query.Category,
                    AfterPublishedAt = after?.PublishedAt,
                    AfterName = after?.Name,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        bool hasMore = rows.Count > limit;
        List<ProductSummaryDto> items = hasMore ? rows.GetRange(0, limit) : rows;
        string? next = hasMore && items.Count > 0 ? Next(sort, search, query.Category, items[^1]).Encode() : null;

        // Computed on every read, as the page's is, and never stored (ADR-295).
        List<ProductSummaryDto> priced =
        [
            .. items.Select(row => row with
            {
                PricePerKilogramOrLitre = PricePerMeasureDto.Of(
                    row.Amount,
                    row.Currency,
                    row.Unit,
                    row.NetContentAmount,
                    row.NetContentUnit)
            })
        ];

        return new CursorPage<ProductSummaryDto>(priced, next);
    }

    // Each page has a statement of its own: an "@After IS NULL OR" predicate cannot seek, so a cursor's page
    // would walk the index from its end rather than from the cursor (ADR-179).
    internal static string Sql(string sort, bool afterCursor, bool inCategory, bool searched)
    {
        bool byName = sort == ProductSort.Name;
        string seek = afterCursor ? byName ? NameSeek : NewestSeek : "";
        string order = byName ? NameOrder : NewestOrder;
        string read = Columns + (searched ? Matched : Listed) + Filters;
        string hint = searched ? Seeks : "";

        return (inCategory ? Subtree + read + InSubtree : read) + seek + order + hint + ";";
    }

    // OPENJSON's array of the ids, spelled here since §4.2 keeps a serialiser out of this layer; a Guid needs no
    // escaping, and the caller has answered an empty match without this statement.
    private static string Json(IReadOnlyCollection<Guid> ids) => "[\"" + string.Join("\",\"", ids) + "\"]";

    private static ProductCursor Next(string sort, string? search, Guid? category, ProductSummaryDto last) =>
        sort == ProductSort.Name
            ? ProductCursor.ForName(search, category, last.Name, last.ProductId)
            : ProductCursor.ForNewest(search, category, last.PublishedAt, last.ProductId);
}
