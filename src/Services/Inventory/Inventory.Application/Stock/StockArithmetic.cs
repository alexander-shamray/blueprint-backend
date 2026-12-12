namespace Inventory.Application.Stock;

/// <summary>
/// ADR-318's arithmetic in SQL, shared by the ledger's statements and the reads so both count one way, and on the
/// database's clock, which is the one a batch's sellable-until instant is compared with.
/// </summary>
public static class StockArithmetic
{
    /// <summary>Whether the <c>inventory.StockBatches</c> row <c>b</c> may still be sold.</summary>
    public const string Sellable = "(b.SellableUntil IS NULL OR b.SellableUntil > SYSDATETIMEOFFSET())";

    /// <summary>Sellable on hand at the location and product of the <c>LocationStocks</c> row <c>s</c>.</summary>
    public const string SellableOnHand =
        $"""
        (
            SELECT COALESCE(SUM(b.OnHand), 0)
            FROM inventory.StockBatches b
            WHERE b.ProductId = s.ProductId
                AND b.LocationId = s.LocationId
                AND {Sellable}
        )
        """;

    /// <summary>
    /// A product's availability: over its enabled locations, sellable on hand less committed, none below zero.
    /// </summary>
    /// <param name="product">The SQL naming the product, a parameter or an outer column; never <c>s</c>'s.</param>
    public static string Available(string product) => Sum($"s.ProductId = {product}");

    /// <summary>One location's part of <see cref="Available"/>, nothing while it is disabled (ADR-332).</summary>
    public static string AvailableAt(string product, string location) =>
        Sum($"s.ProductId = {product} AND s.LocationId = {location}");

    private static string Sum(string rows) =>
        $"""
        (
            SELECT COALESCE(SUM(CASE WHEN f.Free > 0 THEN f.Free ELSE 0 END), 0)
            FROM (
                SELECT Free = {SellableOnHand} - s.Committed
                FROM inventory.LocationStocks s
                    INNER JOIN inventory.Locations l
                        ON l.Id = s.LocationId
                WHERE {rows}
                    AND l.Enabled = 1
            ) f
        )
        """;
}
