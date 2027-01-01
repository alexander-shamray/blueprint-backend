// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>A product's name per locale, beside the one name a line falls back to (ADR-305).</summary>
/// <remarks>A new table the version before never reads, so either version runs against it (§7.4).</remarks>
public partial class AddProductNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductNames",
            schema: "bff",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Locale = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductNames", x => new { x.ProductId, x.Locale });
                table.ForeignKey(
                    name: "FK_ProductNames_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "bff",
                    principalTable: "Products",
                    principalColumn: "ProductId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductNames",
            schema: "bff");
    }
}
