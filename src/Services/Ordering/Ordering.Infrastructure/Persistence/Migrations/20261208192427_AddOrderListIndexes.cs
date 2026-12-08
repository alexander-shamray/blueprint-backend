using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The two orders staff's list is read in, whole and by status (ADR-273); generated from its
/// configuration.</summary>
public partial class AddOrderListIndexes : Migration
{
    private const string Newest = "IX_OrderSummaries_PlacedAt";

    private const string NewestByStatus = "IX_OrderSummaries_Status_PlacedAt";

    private static readonly string[] NewestKey = ["PlacedAt", "OrderId"];

    private static readonly bool[] NewestDescending = [true, true];

    private static readonly string[] NewestByStatusKey = ["Status", "PlacedAt", "OrderId"];

    private static readonly bool[] NewestByStatusDescending = [false, true, true];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: Newest,
            schema: "ordering",
            table: "OrderSummaries",
            columns: NewestKey,
            descending: NewestDescending);

        migrationBuilder.CreateIndex(
            name: NewestByStatus,
            schema: "ordering",
            table: "OrderSummaries",
            columns: NewestByStatusKey,
            descending: NewestByStatusDescending);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: Newest, schema: "ordering", table: "OrderSummaries");
        migrationBuilder.DropIndex(name: NewestByStatus, schema: "ordering", table: "OrderSummaries");
    }
}
