using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Which batches each line of an order was packed from (ADR-359).</summary>
/// <remarks>Defaulted to none: an order older than it, and one the release beside this inserts, says none (§7.4).
/// </remarks>
public partial class AddOrderLineBatches : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Batches",
            schema: "ordering",
            table: "OrderLines",
            type: "nvarchar(max)",
            nullable: false,
            defaultValueSql: "N'[]'");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Batches",
            schema: "ordering",
            table: "OrderLines");
    }
}
