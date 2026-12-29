using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The channel an order asked for, which each of its payments is opened on.</summary>
/// <remarks>Compatible with the version before (§7.4), which never writes the column: null reads as the default.</remarks>
public partial class AddPaymentOrderChannel : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Channel",
            schema: "payments",
            table: "PaymentOrders",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Channel",
            schema: "payments",
            table: "PaymentOrders");
    }
}
