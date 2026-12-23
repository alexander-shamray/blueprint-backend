using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>When the order's goods left, which a supplement applied afterwards is captured by (ADR-373).</summary>
/// <remarks>Compatible with the version before (§7.4): nullable, so its inserts stand, and a null is an order not
/// despatched, or despatched before this release.</remarks>
public partial class AddPaymentOrderDispatchedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DispatchedAt",
            schema: "payments",
            table: "PaymentOrders",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DispatchedAt",
            schema: "payments",
            table: "PaymentOrders");
    }
}
