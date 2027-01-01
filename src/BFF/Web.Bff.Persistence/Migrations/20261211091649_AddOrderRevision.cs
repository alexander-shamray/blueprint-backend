// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps the revision its total and lines were last taken at (ADR-324).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddOrderRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Revision",
            schema: "bff",
            table: "Orders",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Revision",
            schema: "bff",
            table: "Orders");
    }
}
