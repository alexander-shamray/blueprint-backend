using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// What an external system knows a product by (ADR-283). The columns are nullable or defaulted for the release still
/// running beside this one, whose insert omits them (§7.4).
/// </summary>
public partial class AddProductIdentifiers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AccountingName",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ExternalId",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true,
            collation: "Latin1_General_BIN2");

        migrationBuilder.AddColumn<int>(
            name: "MinimumRemainingShelfLifeDays",
            schema: "catalog",
            table: "Products",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "ProductBarcodes",
            schema: "catalog",
            columns: table => new
            {
                Barcode = table.Column<string>(
                    type: "nvarchar(64)",
                    maxLength: 64,
                    nullable: false,
                    collation: "Latin1_General_BIN2"),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductBarcodes", x => new { x.ProductId, x.Barcode });
                table.ForeignKey(
                    name: "FK_ProductBarcodes_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalog",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Products_SellerId_ExternalId",
            schema: "catalog",
            table: "Products",
            columns: ["SellerId", "ExternalId"],
            unique: true,
            filter: "[ExternalId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ProductBarcodes_SellerId_Barcode",
            schema: "catalog",
            table: "ProductBarcodes",
            columns: ["SellerId", "Barcode"],
            unique: true,
            filter: "[SellerId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductBarcodes",
            schema: "catalog");

        migrationBuilder.DropIndex(
            name: "IX_Products_SellerId_ExternalId",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "AccountingName",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "ExternalId",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "MinimumRemainingShelfLifeDays",
            schema: "catalog",
            table: "Products");
    }
}
