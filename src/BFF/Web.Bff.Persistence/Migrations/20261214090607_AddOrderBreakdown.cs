// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps what its total is made of, and each line what is off it and its tax (ADR-341).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes both tables as it did (§7.4).</remarks>
public partial class AddOrderBreakdown : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Breakdown",
            schema: "bff",
            table: "Orders",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "DiscountAmount",
            schema: "bff",
            table: "OrderLines",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxAmount",
            schema: "bff",
            table: "OrderLines",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxRate",
            schema: "bff",
            table: "OrderLines",
            type: "decimal(7,6)",
            precision: 7,
            scale: 6,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_Breakdown",
            schema: "bff",
            table: "Orders",
            sql: "[Breakdown] IS NULL OR [Currency] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_Breakdown",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Breakdown",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "DiscountAmount",
            schema: "bff",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "TaxAmount",
            schema: "bff",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "TaxRate",
            schema: "bff",
            table: "OrderLines");
    }
}
