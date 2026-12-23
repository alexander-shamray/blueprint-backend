using System.Data;
using Catalog.Application.Products.GetProduct;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// §6.5's read side over the write tables with Inventory's projected level (§6.1, §3.2), a keyset seek per ordering
/// tied on <c>Id</c>, narrowed by ADR-306's search, cut in memory (ADR-309), and by ADR-298's category, with no
/// withdrawn product or draft (ADR-074, ADR-292); each row carries its price per kilogram or litre (ADR-295).
/// </summary>
public sealed class GetProductsHandler(IDbConnectionFactory connections, IProductSearch products)
    : IQueryHandler<GetProductsQuery, ProductListPage>
{
    /// <summary>The list's ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 100;

    /// <summary>The rows of a batch of the search's matches (ADR-309), which the handler puts in its order.</summary>
    internal const string SearchedSql = Columns + Matched + Filters + Seeks + ";";

    /// <summary>The ids of a category and every one under it, which a searched page narrows its matches to.</summary>
    internal const string SubtreeSql = Subtree + SubtreeIds + ";";

    /// <summary>A page's names in the locale asked for, else its language's, as ADR-305's reads have it.</summary>
    private const string NamesSql =
        """
        SELECT
            ProductId = p.Id,
            Name      = n.Name
        FROM OPENJSON(@Products) j
        CROSS APPLY (SELECT Id = CAST(j.value AS uniqueidentifier)) p
        CROSS APPLY
        (
            SELECT TOP (1) l.Name
            FROM catalog.ProductLocalisations l
            WHERE l.ProductId = p.Id
                AND l.Locale IN (@Locale, @Language)
            ORDER BY LEN(l.Locale) DESC
        ) n;
        """;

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
            QuantityStep      = p.QuantityStep,
            NetContentAmount  = p.NetContentAmount,
            NetContentUnit    = p.NetContentUnit

        """;

    private const string Listed =
        """
        FROM catalog.Products p

        """;

    private const string Matched =
        """
        FROM OPENJSON(@Matches) j
        INNER JOIN catalog.Products p
            ON p.Id = CAST(j.value AS uniqueidentifier)

        """;

    // Each id of the batch one seek on the key, where TOP's row goal could walk the table for them instead.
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

    private const string SubtreeIds =
        """
        SELECT t.Id
        FROM Subtree t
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

    // A searched page's orderings, run in memory and each tied on the id as the statements' are (ADR-309); the name's
    // ignores case ordinally, so every replica orders alike whatever its culture data, and a cursor reads alike on all.
    private static readonly Comparer<ProductMatch> NewestFirst = Comparer<ProductMatch>.Create(
        (x, y) => y.PublishedAt.CompareTo(x.PublishedAt) is var at and not 0 ? at : y.Id.CompareTo(x.Id));

    private static readonly Comparer<ProductMatch> ByName = Comparer<ProductMatch>.Create(
        (x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name) is var name and not 0
            ? name
            : x.Id.CompareTo(y.Id));

    public async Task<ProductListPage> HandleAsync(GetProductsQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        string sort = query.Ordering;
        string? search = query.Search;

        // GetProductsValidator has refused a readable cursor minted under another query, so one read here is ours.
        ProductCursor? after = ProductCursor.Decode(query.Cursor);

        // One extra row says whether a next page exists, without a COUNT(*).
        (List<(ProductMatch Key, ProductSummaryDto Row)> rows, string? corrected) = search is null
            ? (await ListedAsync(sort, query.Category, after, limit + 1, ct), null)
            : await SearchedAsync(search, sort, query.Category, after, limit + 1, ct);

        bool hasMore = rows.Count > limit;
        string? next = hasMore ? Next(sort, search, query.Category, rows[limit - 1].Key).Encode() : null;

        // After the cut, so a locale moves neither the order nor the cursor, whose name is the product's own (ADR-377).
        List<ProductSummaryDto> page = [.. rows.Take(limit).Select(r => r.Row)];
        Dictionary<Guid, string> names = await NamesAsync(page, query.Locale, ct);

        // Computed on every read, as the page's is, and never stored (ADR-295).
        List<ProductSummaryDto> priced =
        [
            .. page.Select(row => row with
            {
                Name = names.GetValueOrDefault(row.ProductId, row.Name),
                PricePerKilogramOrLitre = PricePerMeasureDto.Of(
                    row.Amount,
                    row.Currency,
                    row.Unit,
                    row.NetContentAmount,
                    row.NetContentUnit)
            })
        ];

        return new ProductListPage(priced, next, corrected);
    }

    // Each page has a statement of its own: an "@After IS NULL OR" predicate cannot seek, so a cursor's page
    // would walk the index from its end rather than from the cursor (ADR-179).
    internal static string Sql(string sort, bool afterCursor, bool inCategory)
    {
        bool byName = sort == ProductSort.Name;
        string seek = afterCursor ? byName ? NameSeek : NewestSeek : "";
        string order = byName ? NameOrder : NewestOrder;
        string read = Columns + Listed + Filters;

        return (inCategory ? Subtree + read + InSubtree : read) + seek + order + ";";
    }

    /// <summary>
    /// The first <paramref name="size"/> matches after <paramref name="after"/> in the page's ordering: one pass and
    /// a partial sort over the matches, however many a common word finds, and only these go to SQL Server (ADR-309).
    /// </summary>
    internal static List<ProductMatch> Batch(
        IEnumerable<ProductMatch> matches,
        string sort,
        ProductMatch? after,
        int size)
    {
        Comparer<ProductMatch> order = sort == ProductSort.Name ? ByName : NewestFirst;
        return [.. matches.Where(m => after is null || order.Compare(m, after) > 0).Order(order).Take(size)];
    }

    private async Task<List<(ProductMatch Key, ProductSummaryDto Row)>> ListedAsync(
        string sort,
        Guid? category,
        ProductCursor? after,
        int take,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        IEnumerable<ProductSummaryDto> rows = await connection.QueryAsync<ProductSummaryDto>(
            new CommandDefinition(
                Sql(sort, after is not null, category is not null),
                new
                {
                    Take = take,
                    Category = category,
                    AfterPublishedAt = after?.PublishedAt,
                    AfterName = after?.Name,
                    AfterId = after?.Id
                },
                cancellationToken: ct));

        return [.. rows.Select(r => (new ProductMatch(r.ProductId, r.Name, r.PublishedAt, null), r))];
    }

    // A batch may hold a product the listing stopped showing after the index read it, or one deleted by hand
    // (ADR-306), which the statement's predicates drop, so the next batch continues past it until the page is full.
    private async Task<(List<(ProductMatch Key, ProductSummaryDto Row)> Rows, string? Corrected)> SearchedAsync(
        string search,
        string sort,
        Guid? category,
        ProductCursor? after,
        int take,
        CancellationToken ct)
    {
        List<(ProductMatch Key, ProductSummaryDto Row)> rows = [];
        ProductSearchResult found = await products.FindAsync(search, ct);
        IReadOnlyCollection<ProductMatch> matches = found.Matches;
        if (matches.Count == 0)
            return (rows, null);

        using IDbConnection connection = connections.Create();
        if (category is not null)
        {
            HashSet<Guid> subtree =
            [
                .. await connection.QueryAsync<Guid>(
                    new CommandDefinition(SubtreeSql, new { Category = category }, cancellationToken: ct))
            ];
            matches = [.. matches.Where(m => m.CategoryId is { } id && subtree.Contains(id))];
        }

        ProductMatch? position = after is null
            ? null
            : new ProductMatch(after.Id, after.Name ?? "", after.PublishedAt ?? default, null);
        while (rows.Count < take)
        {
            // Each batch's pass over the matches runs in memory, so the deadline is read here as well (ADR-309).
            ct.ThrowIfCancellationRequested();
            List<ProductMatch> batch = Batch(matches, sort, position, take - rows.Count);
            if (batch.Count == 0)
                break;

            Dictionary<Guid, ProductSummaryDto> read = (await connection.QueryAsync<ProductSummaryDto>(
                new CommandDefinition(
                    SearchedSql,
                    new { Take = batch.Count, Matches = Json(batch.Select(m => m.Id)) },
                    cancellationToken: ct))).ToDictionary(r => r.ProductId);
            foreach (ProductMatch match in batch)
            {
                if (read.TryGetValue(match.Id, out ProductSummaryDto? row))
                    rows.Add((match, row));
            }

            position = batch[^1];
        }

        return (rows, found.CorrectedQuery);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(
        List<ProductSummaryDto> page,
        string? locale,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(locale) || page.Count == 0)
            return [];

        using IDbConnection connection = connections.Create();
        IEnumerable<(Guid ProductId, string Name)> names = await connection.QueryAsync<(Guid, string)>(
            new CommandDefinition(
                NamesSql,
                new
                {
                    Products = Json(page.Select(row => row.ProductId)),
                    Locale = locale,
                    Language = LocalisationRules.LanguageOf(locale)
                },
                cancellationToken: ct));

        return names.ToDictionary(n => n.ProductId, n => n.Name);
    }

    // OPENJSON's array of the ids, spelled here since §4.2 keeps a serialiser out of this layer; a Guid needs no
    // escaping, and no caller passes an empty set.
    private static string Json(IEnumerable<Guid> ids) => "[\"" + string.Join("\",\"", ids) + "\"]";

    private static ProductCursor Next(string sort, string? search, Guid? category, ProductMatch last) =>
        sort == ProductSort.Name
            ? ProductCursor.ForName(search, category, last.Name, last.Id)
            : ProductCursor.ForNewest(search, category, last.PublishedAt, last.Id);
}
