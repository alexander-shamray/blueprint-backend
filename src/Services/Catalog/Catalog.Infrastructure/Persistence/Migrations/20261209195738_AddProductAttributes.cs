using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A product's attributes (ADR-295). Every column is nullable, for the release still running beside this one, whose
/// insert names none of them (§7.4).
/// </summary>
public partial class AddProductAttributes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Brand",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Composition",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "NetContentAmount",
            schema: "catalog",
            table: "Products",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "NetContentUnit",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ShelfLifeDays",
            schema: "catalog",
            table: "Products",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Brand",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Composition",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "NetContentAmount",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "NetContentUnit",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "ShelfLifeDays",
            schema: "catalog",
            table: "Products");
    }
}
