using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>When an event last added to an order's record, which its retention counts from (ADR-053).</summary>
/// <remarks>Compatible with the version before (§7.4), which names it in no insert and takes the default. A row that
/// exists starts its window at the migration, later than its events and so never too early.</remarks>
public partial class AddOrderLastEventAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastEventAt",
            schema: "receipts",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: false,
            defaultValueSql: "SYSDATETIMEOFFSET()");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_LastEventAt",
            schema: "receipts",
            table: "Orders",
            column: "LastEventAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_LastEventAt",
            schema: "receipts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "LastEventAt",
            schema: "receipts",
            table: "Orders");
    }
}
