using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Widens the line's quantity to <c>decimal(19,3)</c>, release 2 of ADR-282.</summary>
/// <remarks>In place, since every integer is a valid decimal; release 1 reads either type (ADR-282, §7.4).</remarks>
public partial class WidenQuantitiesToDecimal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<decimal>(
            name: "Quantity",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The cast to int truncates without an error, so a line sold by weight would lose its fraction.
        migrationBuilder.Sql(
            """
            IF EXISTS (SELECT 1 FROM ordering.OrderLines WHERE Quantity <> FLOOR(Quantity))
                THROW 50000, 'ordering.OrderLines holds a fractional quantity, which int cannot keep.', 1;
            """);

        migrationBuilder.AlterColumn<int>(
            name: "Quantity",
            schema: "ordering",
            table: "OrderLines",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,3)",
            oldPrecision: 19,
            oldScale: 3);
    }
}
