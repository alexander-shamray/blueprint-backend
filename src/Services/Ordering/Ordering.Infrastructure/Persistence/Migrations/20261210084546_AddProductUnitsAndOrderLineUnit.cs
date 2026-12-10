using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A line's unit, and the table §6.6's price projection keeps each product's unit in (ADR-311).</summary>
/// <remarks>
/// Every line and product before it is a piece, as the publication validator admitted no other (ADR-268), so the
/// column's default is the backfill and a product with no row is read as one.
/// </remarks>
public partial class AddProductUnitsAndOrderLineUnit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Unit",
            schema: "ordering",
            table: "OrderLines",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: false,
            defaultValue: "C62");

        migrationBuilder.CreateTable(
            name: "ProductUnits",
            schema: "ordering",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Unit = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                QuantityStep = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                QuantityTolerance = table.Column<decimal>(
                    type: "decimal(5,4)",
                    precision: 5,
                    scale: 4,
                    nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ProductUnits", x => x.ProductId));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ProductUnits", schema: "ordering");

        migrationBuilder.DropColumn(name: "Unit", schema: "ordering", table: "OrderLines");
    }
}
