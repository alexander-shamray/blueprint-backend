using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Who holds a confirmed order for packing and since when, and the index its queue is read by (ADR-330).
/// </summary>
/// <remarks>Nullable with no backfill: every row before them is an order nobody holds, as is each one the release
/// beside this inserts (§7.4).</remarks>
public partial class AddPackingClaim : Migration
{
    private static readonly string[] QueueKey = ["PlacedAt", "Id"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PackingClaimedAt",
            schema: "ordering",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "PackingClaimedBy",
            schema: "ordering",
            table: "Orders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_PackingQueue",
            schema: "ordering",
            table: "Orders",
            columns: QueueKey,
            filter: "[Status] = N'Confirmed'");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_PackingClaim",
            schema: "ordering",
            table: "Orders",
            sql: "([PackingClaimedBy] IS NULL AND [PackingClaimedAt] IS NULL) OR " +
                "([PackingClaimedBy] IS NOT NULL AND [PackingClaimedAt] IS NOT NULL)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_PackingClaim",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_PackingQueue",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PackingClaimedAt",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PackingClaimedBy",
            schema: "ordering",
            table: "Orders");
    }
}
