using System.Data;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Persistence.Migrations;
using Microsoft.Data.SqlClient;

namespace Inventory.TestSupport;

/// <summary>Arranges and reads stock as the ledger keeps it, a row per location and batch (ADR-318).</summary>
public static class StockRows
{
    /// <summary>ADR-317's first location, which every reset puts back.</summary>
    public static Guid FirstLocation => AddLocations.FirstLocationId;

    // The product's row first, its location's and the batch after, then the level the ledger would have left.
    private static readonly string SeedSql =
        $$"""
        IF NOT EXISTS (SELECT 1 FROM inventory.StockItems WHERE ProductId = {0})
            INSERT INTO inventory.StockItems (ProductId, Available, UpdatedAt) VALUES ({0}, 0, {5});

        IF NOT EXISTS (SELECT 1 FROM inventory.LocationStocks WHERE ProductId = {0} AND LocationId = {1})
            INSERT INTO inventory.LocationStocks (ProductId, LocationId, Committed) VALUES ({0}, {1}, 0);

        UPDATE inventory.LocationStocks
        SET Committed = Committed + {3}
        WHERE ProductId = {0}
            AND LocationId = {1};

        INSERT INTO inventory.StockBatches (ProductId, LocationId, BatchCode, OnHand, SellableUntil)
        VALUES ({0}, {1}, {2}, {4} + {3}, {6});

        UPDATE inventory.StockItems
        SET Available = {{StockArithmetic.Available("{0}")}}
        WHERE ProductId = {0};
        """;

    private static readonly string LevelSql =
        $$"""
        UPDATE inventory.StockItems
        SET Available = {{StockArithmetic.Available("{0}")}}
        WHERE ProductId = {0};
        """;

    /// <summary>
    /// A batch of <paramref name="product"/> selling <paramref name="available"/> beyond the
    /// <paramref name="committed"/> its location holds, at the first location and with no batch unless named.
    /// </summary>
    public static Task SeedAsync(
        ServiceFixture fixture,
        Guid product,
        decimal available,
        decimal committed = 0,
        Guid? location = null,
        string batch = "",
        DateTimeOffset? sellableUntil = null,
        DateTimeOffset? updatedAt = null) =>
        fixture.ExecuteAsync(
            SeedSql,
            product,
            location ?? FirstLocation,
            batch,
            committed,
            available,
            updatedAt ?? DateTimeOffset.UtcNow,
            // Typed, since EF maps no store type for a bare DBNull.
            new SqlParameter { SqlDbType = SqlDbType.DateTimeOffset, Value = sellableUntil ?? (object)DBNull.Value });

    /// <summary>Sets the count with no batch at the first location, as a stock-take behind the ledger's back.</summary>
    public static async Task SetOnHandAsync(ServiceFixture fixture, Guid product, decimal onHand)
    {
        await fixture.ExecuteAsync(
            """
            UPDATE inventory.StockBatches
            SET OnHand = {2}
            WHERE ProductId = {0}
                AND LocationId = {1}
                AND BatchCode = N'';
            """,
            product,
            FirstLocation,
            onHand);
        await fixture.ExecuteAsync(LevelSql, product);
    }

    /// <summary>The product's level as the ledger's last statement stored it.</summary>
    public static Task<decimal> AvailableAsync(ServiceFixture fixture, Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = Available FROM inventory.StockItems WHERE ProductId = {0}",
            product);

    /// <summary>What every location has committed of the product.</summary>
    public static Task<decimal> CommittedAsync(ServiceFixture fixture, Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = COALESCE(SUM(Committed), 0) FROM inventory.LocationStocks WHERE ProductId = {0}",
            product);

    /// <summary>What every location holds of the product, sellable or not.</summary>
    public static Task<decimal> OnHandAsync(ServiceFixture fixture, Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = COALESCE(SUM(OnHand), 0) FROM inventory.StockBatches WHERE ProductId = {0}",
            product);
}
