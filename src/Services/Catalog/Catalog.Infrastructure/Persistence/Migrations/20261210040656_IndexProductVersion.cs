using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>Indexes the row version, the seek of the product search index's delta (ADR-306).</summary>
public partial class IndexProductVersion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_Version",
            schema: "catalog",
            table: "Products",
            column: "Version");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_Version",
            schema: "catalog",
            table: "Products");
    }
}
