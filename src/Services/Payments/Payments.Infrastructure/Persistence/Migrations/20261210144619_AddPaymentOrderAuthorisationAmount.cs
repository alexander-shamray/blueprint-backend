using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The amount <c>AuthorisePayment</c> must ask for, beside the total, on the record of an order (ADR-315).
/// </summary>
/// <remarks>Compatible with the version before (§7.4): nullable, so its inserts stand, and a null reads as the total,
/// which every order placed before this was authorised for.</remarks>
public partial class AddPaymentOrderAuthorisationAmount : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "AuthorisationAmount",
            schema: "payments",
            table: "PaymentOrders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AuthorisationAmount",
            schema: "payments",
            table: "PaymentOrders");
    }
}
