using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>The category a product is taxed in (ADR-340), null for every row older than the column, which the release
/// still running beside this one inserts without naming (§7.4).</summary>
public partial class AddProductTaxCategory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "TaxCategory",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "TaxCategory",
            schema: "catalog",
            table: "Products");
}
