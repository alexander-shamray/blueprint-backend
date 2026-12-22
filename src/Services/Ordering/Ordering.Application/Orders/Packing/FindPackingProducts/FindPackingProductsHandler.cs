using System.Data;
using Common.Application;
using Common.Domain;
using Dapper;
using Ordering.Domain.Common;

namespace Ordering.Application.Orders.Packing.FindPackingProducts;

/// <summary>The packer's product search, over the names, barcodes, units and prices §6.6's projections keep here
/// (ADR-333, ADR-360).</summary>
public sealed class FindPackingProductsHandler(IDbConnectionFactory connections)
    : IQueryHandler<FindPackingProductsQuery, CursorPage<PackingProduct>>
{
    public const int DefaultLimit = 20;

    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 100;

    // The page is cut before the prices are joined, so a product priced in two currencies is one of its rows. What
    // it leaves out is what IProductPriceReader refuses, and no unit row is a piece, as it is there (ADR-311).
    private const string FirstPage =
        """
        SELECT
            page.ProductId,
            page.Name,
            Unit         = COALESCE(u.Unit, @Piece),
            QuantityStep = COALESCE(u.QuantityStep, 1),
            pr.Amount,
            pr.Currency
        FROM (
            SELECT TOP (@Take)
                p.ProductId,
                p.Name
            FROM ordering.Products p
            WHERE EXISTS (
                    SELECT 1
                    FROM ordering.ProductPrices a
                    WHERE a.ProductId = p.ProductId
                        AND a.IsAvailable = 1)
                AND NOT EXISTS (
                    SELECT 1
                    FROM ordering.ProductSuspensions s
                    WHERE s.ProductId = p.ProductId
                        AND s.IsSuspended = 1)
                AND (
                    NOT EXISTS (
                        SELECT 1
                        FROM STRING_SPLIT(@Patterns, N' ') w
                        WHERE p.Name NOT LIKE w.value ESCAPE N'\')
                    OR EXISTS (
                        SELECT 1
                        FROM ordering.ProductBarcodes b
                        WHERE b.ProductId = p.ProductId
                            AND b.Barcode = @Barcode))
        """;

    private const string AfterCursor =
        """

                AND p.Name >= @AfterName
                AND (p.Name > @AfterName OR p.ProductId > @AfterId)
        """;

    private const string ByName =
        """

            ORDER BY p.Name, p.ProductId
        ) page
        INNER JOIN ordering.ProductPrices pr
            ON pr.ProductId = page.ProductId
            AND pr.IsAvailable = 1
        LEFT JOIN ordering.ProductUnits u
            ON u.ProductId = page.ProductId
        ORDER BY page.Name, page.ProductId, pr.Currency;
        """;

    public async Task<CursorPage<PackingProduct>> HandleAsync(FindPackingProductsQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);
        (string Name, Guid ProductId)? after = PackingProductCursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        // One extra product says whether a next page exists, without a COUNT(*).
        IEnumerable<Row> rows = await connection.QueryAsync<Row>(
            new CommandDefinition(
                Sql(after is not null),
                new
                {
                    Take = limit + 1,
                    Patterns = Patterns(query.Query),
                    Barcode = query.Query?.Trim(),
                    Piece = UnitsOfMeasure.Piece,
                    AfterName = after?.Name,
                    AfterId = after?.ProductId
                },
                cancellationToken: ct));

        // GroupBy yields its groups in the order their keys first came, which is the statement's.
        PackingProduct[] found =
        [
            .. rows
                .GroupBy(r => r.ProductId)
                .Select(g => new PackingProduct(
                    g.Key,
                    g.First().Name,
                    g.First().Unit,
                    g.First().QuantityStep,
                    [.. g.Select(r => new PackingPrice(Money.Of(r.Amount, r.Currency).Amount, r.Currency))]))
        ];
        PackingProduct[] items = found[..Math.Min(found.Length, limit)];

        return new CursorPage<PackingProduct>(
            items,
            found.Length > limit ? PackingProductCursor.Encode(items[^1].Name, items[^1].ProductId) : null);
    }

    internal static string Sql(bool afterCursor) => FirstPage + (afterCursor ? AfterCursor : "") + ByName;

    /// <summary>A pattern for each word, a space between them, which no word holds; every name for a blank query.
    /// </summary>
    private static string Patterns(string? query) =>
        string.IsNullOrWhiteSpace(query)
            ? "%"
            : string.Join(
                ' ',
                query
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => $"%{Escape(word)}%"));

    private static string Escape(string word) =>
        word
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal)
            .Replace("[", @"\[", StringComparison.Ordinal);

    private sealed record Row
    {
        public Guid ProductId { get; init; }

        public string Name { get; init; } = null!;

        public string Unit { get; init; } = null!;

        public decimal QuantityStep { get; init; }

        public decimal Amount { get; init; }

        public string Currency { get; init; } = null!;
    }
}
