using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A category's name per locale (ADR-376), in a table of its own, which the release running beside this one never
/// names (§7.4).
/// </summary>
public partial class AddCategoryLocalisations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CategoryLocalisations",
            schema: "catalog",
            columns: table => new
            {
                Locale = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CategoryLocalisations", x => new { x.CategoryId, x.Locale });
                table.ForeignKey(
                    name: "FK_CategoryLocalisations_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalSchema: "catalog",
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CategoryLocalisations",
            schema: "catalog");
    }
}
