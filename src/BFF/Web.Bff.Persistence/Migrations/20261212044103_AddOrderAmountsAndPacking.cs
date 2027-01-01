// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps the amount to authorise and its packing, and a line its unit and what was ordered.</summary>
/// <remarks>Additive and nullable (ADR-329), so the version before reads and writes both tables as it did (§7.4).
/// </remarks>
public partial class AddOrderAmountsAndPacking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "AuthorisationAmount",
            schema: "bff",
            table: "Orders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PackedAt",
            schema: "bff",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "OrderedQuantity",
            schema: "bff",
            table: "OrderLines",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Unit",
            schema: "bff",
            table: "OrderLines",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_AuthorisationAmount",
            schema: "bff",
            table: "Orders",
            sql: "[AuthorisationAmount] IS NULL OR [Currency] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_AuthorisationAmount",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "AuthorisationAmount",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PackedAt",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "OrderedQuantity",
            schema: "bff",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "Unit",
            schema: "bff",
            table: "OrderLines");
    }
}
