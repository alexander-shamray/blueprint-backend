using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Each product's barcodes, which the packer's search matches, and when they were last stated (ADR-360).
/// </summary>
/// <remarks>Created empty: a product identified before this has none until a change or Catalog's republish sends them
/// (ADR-090).</remarks>
public partial class AddProductBarcodes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductBarcodes",
            schema: "ordering",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Barcode = table.Column<string>(
                    type: "nvarchar(64)",
                    maxLength: 64,
                    nullable: false,
                    collation: "Latin1_General_BIN2")
            },
            constraints: table => table.PrimaryKey("PK_ProductBarcodes", x => new { x.ProductId, x.Barcode }));

        migrationBuilder.CreateTable(
            name: "ProductBarcodeStamps",
            schema: "ordering",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ProductBarcodeStamps", x => x.ProductId));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductBarcodes",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "ProductBarcodeStamps",
            schema: "ordering");
    }
}
