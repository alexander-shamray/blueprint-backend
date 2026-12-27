using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>The supplements an order's packing named, and which payment each capture was, so its sale receipt waits for
/// the capture of each (ADR-411).</summary>
/// <remarks>Compatible with the version before (§7.4), whose inserts name neither column: both are nullable.</remarks>
public partial class AddOrderSupplementSequences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SupplementSequences",
            schema: "receipts",
            table: "Orders",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Sequence",
            schema: "receipts",
            table: "OrderCaptures",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SupplementSequences",
            schema: "receipts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Sequence",
            schema: "receipts",
            table: "OrderCaptures");
    }
}
