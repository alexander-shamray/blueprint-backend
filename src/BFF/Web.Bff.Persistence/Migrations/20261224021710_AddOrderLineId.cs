// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order's line keeps the id Ordering gave it, which a refund names it by (ADR-361).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddOrderLineId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "LineId",
            schema: "bff",
            table: "OrderLines",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LineId",
            schema: "bff",
            table: "OrderLines");
    }
}
