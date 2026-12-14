using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What an order costs beside its lines, and what is taken off either (ADR-339).</summary>
/// <remarks>A new table and defaulted columns, so the version before reads and writes every table as it did (§7.4).
/// </remarks>
public partial class AddOrderChargesAndDiscounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "DiscountAmount",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "Discounts",
            schema: "ordering",
            table: "OrderLines",
            type: "nvarchar(max)",
            nullable: false,
            defaultValueSql: "N'[]'");

        migrationBuilder.CreateTable(
            name: "OrderCharges",
            schema: "ordering",
            columns: table => new
            {
                Kind = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Discounts = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "N'[]'"),
                DiscountAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                TaxAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                TaxCategory = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                TaxRate = table.Column<decimal>(type: "decimal(7,6)", precision: 7, scale: 6, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderCharges", x => new { x.OrderId, x.Kind });
                table.ForeignKey(
                    name: "FK_OrderCharges_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderCharges",
            schema: "ordering");

        migrationBuilder.DropColumn(
            name: "DiscountAmount",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "Discounts",
            schema: "ordering",
            table: "OrderLines");
    }
}
