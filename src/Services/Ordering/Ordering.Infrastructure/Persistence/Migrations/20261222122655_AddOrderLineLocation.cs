using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Where each line of an order is filled from (ADR-358).</summary>
/// <remarks>Nullable with no default: an order older than it, and one the release beside this inserts, does not say
/// (§7.4).</remarks>
public partial class AddOrderLineLocation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "LocationId",
            schema: "ordering",
            table: "OrderLines",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LocationId",
            schema: "ordering",
            table: "OrderLines");
    }
}
