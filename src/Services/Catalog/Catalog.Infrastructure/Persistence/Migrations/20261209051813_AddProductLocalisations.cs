using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A product's description, and its name and description per locale (ADR-284). The column is nullable and the table
/// new, for the release still running beside this one, whose insert names neither (§7.4).
/// </summary>
public partial class AddProductLocalisations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Description",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(4000)",
            maxLength: 4000,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ProductLocalisations",
            schema: "catalog",
            columns: table => new
            {
                Locale = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductLocalisations", x => new { x.ProductId, x.Locale });
                table.ForeignKey(
                    name: "FK_ProductLocalisations_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalog",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductLocalisations",
            schema: "catalog");

        migrationBuilder.DropColumn(
            name: "Description",
            schema: "catalog",
            table: "Products");
    }
}
