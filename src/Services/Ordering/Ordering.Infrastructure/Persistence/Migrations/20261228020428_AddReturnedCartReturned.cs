using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What a copy's last return brought back, by which a repeat of it is known (ADR-355).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddReturnedCartReturned : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "Returned",
            schema: "ordering",
            table: "ReturnedCarts",
            type: "nvarchar(max)",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "Returned",
            schema: "ordering",
            table: "ReturnedCarts");
}
