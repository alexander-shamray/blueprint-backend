using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps what Payments took and when, which no response returns yet (ADR-257).</summary>
/// <remarks>
/// Additive and nullable, and the currency's constraint is widened to count the new amount, so the version
/// before reads and writes the table as it did (§7.4). Down clears the currency of a row only a capture gave
/// one, which the narrower constraint would refuse.
/// </remarks>
public partial class AddOrderCapture : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_PaymentCurrency",
            schema: "bff",
            table: "Orders");

        migrationBuilder.AddColumn<decimal>(
            name: "CapturedAmount",
            schema: "bff",
            table: "Orders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CapturedAt",
            schema: "bff",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_Capture",
            schema: "bff",
            table: "Orders",
            sql: "([CapturedAt] IS NULL AND [CapturedAmount] IS NULL) OR " +
                "([CapturedAt] IS NOT NULL AND [CapturedAmount] IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_PaymentCurrency",
            schema: "bff",
            table: "Orders",
            sql: "([PaymentCurrency] IS NULL AND [AuthorisedAmount] IS NULL AND [CapturedAmount] IS NULL AND " +
                "[RefundedAmount] IS NULL) OR ([PaymentCurrency] IS NOT NULL AND " +
                "([AuthorisedAmount] IS NOT NULL OR [CapturedAmount] IS NOT NULL OR " +
                "[RefundedAmount] IS NOT NULL))");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_Capture",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_PaymentCurrency",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "CapturedAmount",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "CapturedAt",
            schema: "bff",
            table: "Orders");

        migrationBuilder.Sql(
            "UPDATE bff.Orders SET PaymentCurrency = NULL " +
            "WHERE PaymentCurrency IS NOT NULL AND AuthorisedAmount IS NULL AND RefundedAmount IS NULL;");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_PaymentCurrency",
            schema: "bff",
            table: "Orders",
            sql: "([PaymentCurrency] IS NULL AND [AuthorisedAmount] IS NULL AND [RefundedAmount] IS NULL) OR " +
                "([PaymentCurrency] IS NOT NULL AND " +
                "([AuthorisedAmount] IS NOT NULL OR [RefundedAmount] IS NOT NULL))");
    }
}
