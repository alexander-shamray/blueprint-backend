using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The revision of the last amendment the order's total was replaced by (ADR-322).</summary>
/// <remarks>Compatible with the version before (§7.4): nullable, so its inserts stand, and a null is an order never
/// amended, whose total is the one placed.</remarks>
public partial class AddPaymentOrderRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Revision",
            schema: "payments",
            table: "PaymentOrders",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Revision",
            schema: "payments",
            table: "PaymentOrders");
    }
}
