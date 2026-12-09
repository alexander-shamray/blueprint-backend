using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A product's gallery (ADR-300), a table of its own, which the release still running beside this one never reads
/// or writes (§7.4).
/// </summary>
public partial class AddProductGallery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "ProductGalleryImages",
            schema: "catalog",
            columns: table => new
            {
                Key = table.Column<string>(
                    type: "nvarchar(87)",
                    maxLength: 87,
                    nullable: false,
                    collation: "Latin1_General_BIN2"),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Url = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                Position = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductGalleryImages", x => new { x.ProductId, x.Key });
                table.ForeignKey(
                    name: "FK_ProductGalleryImages_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalog",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(
            name: "ProductGalleryImages",
            schema: "catalog");
}
