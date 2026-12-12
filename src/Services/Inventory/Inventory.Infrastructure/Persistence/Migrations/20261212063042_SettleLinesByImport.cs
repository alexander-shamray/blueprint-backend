using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>
/// A reservation line's settled mark, set on every line already fulfilled, whose commitment ended with its despatch;
/// the snapshot that last named a batch; and what an import left a location short by, with its claim (ADR-332).
/// </summary>
public partial class SettleLinesByImport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "SnapshotId",
            schema: "inventory",
            table: "StockBatches",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Settled",
            schema: "inventory",
            table: "ReservationLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "Shortfall",
            schema: "inventory",
            table: "LocationStocks",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<bool>(
            name: "ShortfallCounted",
            schema: "inventory",
            table: "LocationStocks",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.Sql(
            """
            UPDATE rl
            SET Settled = 1
            FROM inventory.ReservationLines rl
                INNER JOIN inventory.Reservations r
                    ON r.OrderId = rl.OrderId
            WHERE r.Status = N'Fulfilled';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SnapshotId",
            schema: "inventory",
            table: "StockBatches");

        migrationBuilder.DropColumn(
            name: "Settled",
            schema: "inventory",
            table: "ReservationLines");

        migrationBuilder.DropColumn(
            name: "Shortfall",
            schema: "inventory",
            table: "LocationStocks");

        migrationBuilder.DropColumn(
            name: "ShortfallCounted",
            schema: "inventory",
            table: "LocationStocks");
    }
}
