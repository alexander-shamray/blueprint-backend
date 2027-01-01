// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps what its pending payment asks of the customer, its kind and expiry (ADR-248).</summary>
/// <remarks>Additive and nullable, so the version before reads the table as it did (§7.4).</remarks>
public partial class AddOrderPaymentAction : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaymentActionExpiresAt",
            schema: "bff",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentActionKind",
            schema: "bff",
            table: "Orders",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_PaymentAction",
            schema: "bff",
            table: "Orders",
            sql: "([PaymentActionKind] IS NULL AND [PaymentActionExpiresAt] IS NULL) OR " +
                "([PaymentActionKind] IS NOT NULL AND [PaymentActionExpiresAt] IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_PaymentActionKind",
            schema: "bff",
            table: "Orders",
            sql: "[PaymentActionKind] IN (N'redirect', N'display')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_PaymentAction",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_PaymentActionKind",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PaymentActionExpiresAt",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PaymentActionKind",
            schema: "bff",
            table: "Orders");
    }
}
