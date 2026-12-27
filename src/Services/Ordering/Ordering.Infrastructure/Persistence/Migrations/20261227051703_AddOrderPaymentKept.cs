using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What was kept of an order's first payment, which bounds the amount held until an amendment does
/// (ADR-410).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddOrderPaymentKept : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<decimal>(
            name: "PaymentKept",
            schema: "ordering",
            table: "Orders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "PaymentKept",
            schema: "ordering",
            table: "Orders");
}
