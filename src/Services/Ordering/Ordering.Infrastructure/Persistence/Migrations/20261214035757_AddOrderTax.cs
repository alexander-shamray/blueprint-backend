using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What an order line is taxed at and the name it was sold under, and the category a product is published in
/// (ADR-337).</summary>
/// <remarks>Nullable or defaulted, so the version before reads and writes every table as it did (§7.4): what it
/// inserts meanwhile bears no tax.</remarks>
public partial class AddOrderTax : Migration
{
    // Orders still to be packed alone, since no later event carries a line, which also bounds the write.
    private const string NameOpenLines =
        """
        UPDATE l
        SET ProductName = p.Name
        FROM ordering.OrderLines l
        INNER JOIN ordering.Orders o
            ON o.Id = l.OrderId
        INNER JOIN ordering.Products p
            ON p.ProductId = l.ProductId
        WHERE o.Status IN (N'AwaitingStock', N'AwaitingPayment', N'Confirmed');
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TaxCategory",
            schema: "ordering",
            table: "ProductUnits",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "PricesIncludeTax",
            schema: "ordering",
            table: "Orders",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "ProductName",
            schema: "ordering",
            table: "OrderLines",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxAmount",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "TaxCategory",
            schema: "ordering",
            table: "OrderLines",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "TaxRate",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(7,6)",
            precision: 7,
            scale: 6,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.Sql(NameOpenLines);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TaxCategory",
            schema: "ordering",
            table: "ProductUnits");

        migrationBuilder.DropColumn(
            name: "PricesIncludeTax",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ProductName",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "TaxAmount",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "TaxCategory",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "TaxRate",
            schema: "ordering",
            table: "OrderLines");
    }
}
