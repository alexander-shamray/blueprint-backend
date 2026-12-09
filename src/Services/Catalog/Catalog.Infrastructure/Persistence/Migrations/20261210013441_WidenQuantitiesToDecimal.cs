using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>Widens the stock-level copy to <c>decimal(19,3)</c>, release 2 of ADR-282.</summary>
/// <remarks>In place, since every integer is a valid decimal; release 1 reads either type (ADR-282, §7.4).</remarks>
public partial class WidenQuantitiesToDecimal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<decimal>(
            name: "QuantityAvailable",
            schema: "catalog",
            table: "StockLevels",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<int>(
            name: "QuantityAvailable",
            schema: "catalog",
            table: "StockLevels",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,3)",
            oldPrecision: 19,
            oldScale: 3);
    }
}
