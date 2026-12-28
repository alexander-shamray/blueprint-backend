using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>Widens the stock counts and a reservation line's quantity to <c>decimal(19,3)</c>, release 2 of ADR-282.</summary>
/// <remarks>In place, since every integer is a valid decimal; release 1 reads either type (ADR-282, §7.4).</remarks>
public partial class WidenQuantitiesToDecimal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<decimal>(
            name: "Available",
            schema: "inventory",
            table: "StockItems",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AlterColumn<decimal>(
            name: "Reserved",
            schema: "inventory",
            table: "StockItems",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AlterColumn<decimal>(
            name: "Quantity",
            schema: "inventory",
            table: "ReservationLines",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The cast to int truncates without an error, so stock kept by weight would lose its fraction.
        migrationBuilder.Sql(
            """
            IF EXISTS (
                SELECT 1 FROM inventory.StockItems
                WHERE Available <> FLOOR(Available) OR Reserved <> FLOOR(Reserved))
                THROW 50000, 'inventory.StockItems holds a fractional quantity, which int cannot keep.', 1;

            IF EXISTS (SELECT 1 FROM inventory.ReservationLines WHERE Quantity <> FLOOR(Quantity))
                THROW 50000, 'inventory.ReservationLines holds a fractional quantity, which int cannot keep.', 1;
            """);

        migrationBuilder.AlterColumn<int>(
            name: "Available",
            schema: "inventory",
            table: "StockItems",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,3)",
            oldPrecision: 19,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "Reserved",
            schema: "inventory",
            table: "StockItems",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,3)",
            oldPrecision: 19,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "Quantity",
            schema: "inventory",
            table: "ReservationLines",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,3)",
            oldPrecision: 19,
            oldScale: 3);
    }
}
