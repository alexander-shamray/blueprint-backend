using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>
/// Moves each product's one pool onto the first location as a count with no batch, what it had reserved becoming what
/// that location has committed, and places every held reservation line there (ADR-318).
/// </summary>
/// <remarks>An upgrade across it needs downtime, as ADR-318's note of 2026-12-28 says.</remarks>
public partial class KeepStockPerLocationAndBatch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "LocationId",
            schema: "inventory",
            table: "ReservationLines",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "LocationStocks",
            schema: "inventory",
            columns: table => new
            {
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Committed = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationStocks", x => new { x.ProductId, x.LocationId });
                table.ForeignKey(
                    name: "FK_LocationStocks_StockItems_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "inventory",
                    principalTable: "StockItems",
                    principalColumn: "ProductId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "StockBatches",
            schema: "inventory",
            columns: table => new
            {
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BatchCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OnHand = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                Expiry = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                SellableUntil = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StockBatches", x => new { x.ProductId, x.LocationId, x.BatchCode });
                table.ForeignKey(
                    name: "FK_StockBatches_StockItems_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "inventory",
                    principalTable: "StockItems",
                    principalColumn: "ProductId",
                    onDelete: ReferentialAction.Cascade);
            });

        // On hand was available plus reserved; a failed reservation's lines took nothing, so they stay unplaced.
        migrationBuilder.Sql(
            $"""
            INSERT INTO inventory.LocationStocks (ProductId, LocationId, Committed)
            SELECT i.ProductId, '{AddLocations.FirstLocationId}', i.Reserved
            FROM inventory.StockItems i;

            INSERT INTO inventory.StockBatches (ProductId, LocationId, BatchCode, OnHand)
            SELECT i.ProductId, '{AddLocations.FirstLocationId}', N'', i.Available + i.Reserved
            FROM inventory.StockItems i;

            UPDATE rl
            SET LocationId = '{AddLocations.FirstLocationId}'
            FROM inventory.ReservationLines rl
                INNER JOIN inventory.Reservations r
                    ON r.OrderId = rl.OrderId
            WHERE r.Status <> 'Failed';
            """);

        migrationBuilder.DropColumn(
            name: "Reserved",
            schema: "inventory",
            table: "StockItems");
    }

    // Back to one pool, summed over every location, which is exact while the first is the only one stocked.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "Reserved",
            schema: "inventory",
            table: "StockItems",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.Sql(
            """
            UPDATE i
            SET
                Reserved = COALESCE((
                    SELECT SUM(s.Committed) FROM inventory.LocationStocks s WHERE s.ProductId = i.ProductId
                ), 0),
                Available = COALESCE((
                    SELECT SUM(b.OnHand) FROM inventory.StockBatches b WHERE b.ProductId = i.ProductId
                ), 0) - COALESCE((
                    SELECT SUM(s.Committed) FROM inventory.LocationStocks s WHERE s.ProductId = i.ProductId
                ), 0)
            FROM inventory.StockItems i;
            """);

        migrationBuilder.DropTable(
            name: "LocationStocks",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "StockBatches",
            schema: "inventory");

        migrationBuilder.DropColumn(
            name: "LocationId",
            schema: "inventory",
            table: "ReservationLines");
    }
}
