using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>
/// The row saying how far the expiry sweep has gone, which its first pass adds, and the seek its passes make over the
/// batches that will stop being sellable (ADR-328).
/// </summary>
public partial class AddExpirySweep : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ExpirySweeps",
            schema: "inventory",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false),
                SweptThrough = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExpirySweeps", x => x.Id);
                table.CheckConstraint("CK_ExpirySweeps_Id", "[Id] = 1");
            });

        migrationBuilder.CreateIndex(
            name: "IX_StockBatches_SellableUntil",
            schema: "inventory",
            table: "StockBatches",
            column: "SellableUntil",
            filter: "[SellableUntil] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ExpirySweeps",
            schema: "inventory");

        migrationBuilder.DropIndex(
            name: "IX_StockBatches_SellableUntil",
            schema: "inventory",
            table: "StockBatches");
    }
}
