using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// What a product is sold in (ADR-268). Each default is a piece's, which every existing row is, and it stays for the
/// release still running beside this one, whose insert omits the columns (§7.4).
/// </summary>
public partial class AddProductUnitStepAndTolerance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "QuantityStep",
            schema: "catalog",
            table: "Products",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: false,
            defaultValue: 1m);

        migrationBuilder.AddColumn<decimal>(
            name: "QuantityTolerance",
            schema: "catalog",
            table: "Products",
            type: "decimal(5,4)",
            precision: 5,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "Unit",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: false,
            defaultValue: "C62");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "QuantityStep",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "QuantityTolerance",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Unit",
            schema: "catalog",
            table: "Products");
    }
}
