using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>An index on an order record's customer, so an erasure's held update (ADR-141) seeks its subject rather
/// than holding every customer's orders.</summary>
public partial class AddPaymentOrdersCustomerIdIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_PaymentOrders_CustomerId",
            schema: "payments",
            table: "PaymentOrders",
            column: "CustomerId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PaymentOrders_CustomerId",
            schema: "payments",
            table: "PaymentOrders");
    }
}
