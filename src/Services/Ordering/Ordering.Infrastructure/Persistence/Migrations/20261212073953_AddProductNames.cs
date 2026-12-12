using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A product's name, which the packing reads show and search, and the index the search pages by (ADR-333).
/// </summary>
/// <remarks>Created empty: a product named before this has no row until a rename or Catalog's republish sends one
/// (ADR-090).</remarks>
public partial class AddProductNames : Migration
{
    private static readonly string[] NameOrder = ["Name", "ProductId"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Products",
            schema: "ordering",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                NamedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Products", x => x.ProductId));

        migrationBuilder.CreateIndex(
            name: "IX_Products_Name",
            schema: "ordering",
            table: "Products",
            columns: NameOrder);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(
            name: "Products",
            schema: "ordering");
}
