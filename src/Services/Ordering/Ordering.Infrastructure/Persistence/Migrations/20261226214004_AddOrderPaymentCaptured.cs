using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Whether Payments has taken money for an order, after which an amendment's difference is given back
/// (ADR-398).</summary>
/// <remarks>Additive, with a default, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddOrderPaymentCaptured : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "PaymentCaptured",
            schema: "ordering",
            table: "Orders",
            type: "bit",
            nullable: false,
            defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "PaymentCaptured",
            schema: "ordering",
            table: "Orders");
}
