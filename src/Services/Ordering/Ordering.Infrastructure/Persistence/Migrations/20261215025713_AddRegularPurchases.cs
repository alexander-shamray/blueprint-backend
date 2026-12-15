using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What each customer buys regularly, and who has that switched off (ADR-353).</summary>
public partial class AddRegularPurchases : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RegularPurchaseOptOuts",
            schema: "ordering",
            columns: table => new
            {
                CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SwitchedOffAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                ErasedUnder = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_RegularPurchaseOptOuts", x => x.CustomerId));

        migrationBuilder.CreateTable(
            name: "RegularPurchases",
            schema: "ordering",
            columns: table => new
            {
                CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PurchaseDays = table.Column<int>(type: "int", nullable: false),
                FirstBoughtAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LastBoughtAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LastQuantity = table.Column<decimal>(
                    type: "decimal(19,3)",
                    precision: 19,
                    scale: 3,
                    nullable: false),
                RunsOutAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_RegularPurchases", x => new { x.CustomerId, x.ProductId }));

        migrationBuilder.CreateIndex(
            name: "IX_RegularPurchases_LastBoughtAt",
            schema: "ordering",
            table: "RegularPurchases",
            column: "LastBoughtAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RegularPurchases",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "RegularPurchaseOptOuts",
            schema: "ordering");
    }
}
