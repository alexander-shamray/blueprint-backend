using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>How much of each payment goes back at once, which its order's sale receipt waits for (ADR-399).</summary>
/// <remarks>Compatible with the version before (§7.4), whose inserts name no such column: it has a default.</remarks>
public partial class AddCaptureReturning : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<decimal>(
            name: "Returning",
            schema: "receipts",
            table: "OrderCaptures",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "Returning",
            schema: "receipts",
            table: "OrderCaptures");
}
