using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>An order's revision and the amendments it applied, each line's ordered quantity, and the summary's
/// revision (ADR-319).</summary>
/// <remarks>No backfill: every row before them was never amended, so revision zero, no amendments and a null ordered
/// quantity, which reads as the line's quantity, are what each row already is; the defaults serve the release beside
/// this, which inserts rows without them (ADR-315's pattern).</remarks>
public partial class AddOrderAmendments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Revision",
            schema: "ordering",
            table: "OrderSummaries",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Amendments",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(max)",
            nullable: false,
            defaultValueSql: "N'[]'");

        migrationBuilder.AddColumn<int>(
            name: "Revision",
            schema: "ordering",
            table: "Orders",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<decimal>(
            name: "OrderedQuantity",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Revision",
            schema: "ordering",
            table: "OrderSummaries");

        migrationBuilder.DropColumn(
            name: "Amendments",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Revision",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "OrderedQuantity",
            schema: "ordering",
            table: "OrderLines");
    }
}
