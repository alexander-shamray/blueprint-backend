// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>When an order's newest fiscal receipt was issued (ADR-366).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddOrderReceiptIssuedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ReceiptIssuedAt",
            schema: "bff",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ReceiptIssuedAt",
            schema: "bff",
            table: "Orders");
    }
}
