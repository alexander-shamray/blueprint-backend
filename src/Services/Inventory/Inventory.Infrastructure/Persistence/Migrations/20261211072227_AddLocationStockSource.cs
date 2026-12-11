using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>
/// Gives every location a stock source and the instant its stock was last confirmed; each one there is counted by hand,
/// as before, and none has been confirmed by an import (ADR-321).
/// </summary>
public partial class AddLocationStockSource : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "StockAsOf",
            schema: "inventory",
            table: "Locations",
            type: "datetimeoffset(7)",
            nullable: true);

        // The default fills the rows already there; EF names the source on every insert after.
        migrationBuilder.AddColumn<string>(
            name: "StockSource",
            schema: "inventory",
            table: "Locations",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "Local");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "StockAsOf",
            schema: "inventory",
            table: "Locations");

        migrationBuilder.DropColumn(
            name: "StockSource",
            schema: "inventory",
            table: "Locations");
    }
}
