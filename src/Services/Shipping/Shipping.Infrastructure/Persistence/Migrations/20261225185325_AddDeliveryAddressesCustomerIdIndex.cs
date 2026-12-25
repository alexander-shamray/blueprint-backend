using Microsoft.EntityFrameworkCore.Migrations;

namespace Shipping.Infrastructure.Persistence.Migrations;

/// <summary>An index on a delivery address's customer, so an erasure's held read and delete (ADR-146) seek their
/// subject rather than holding every customer's addresses.</summary>
public partial class AddDeliveryAddressesCustomerIdIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_DeliveryAddresses_CustomerId",
            schema: "shipping",
            table: "DeliveryAddresses",
            column: "CustomerId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_DeliveryAddresses_CustomerId",
            schema: "shipping",
            table: "DeliveryAddresses");
    }
}
