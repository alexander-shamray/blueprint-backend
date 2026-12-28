using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>Which attempt at its first payment an order is on, and the highest one ended.</summary>
/// <remarks>Compatible with the version before (§7.4): its inserts take attempt 1 by default, and the other two are
/// nullable.</remarks>
public partial class AddPaymentOrderAttempt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Attempt",
            schema: "payments",
            table: "PaymentOrders",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AttemptEndedAt",
            schema: "payments",
            table: "PaymentOrders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EndedAttempt",
            schema: "payments",
            table: "PaymentOrders",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Attempt",
            schema: "payments",
            table: "PaymentOrders");

        migrationBuilder.DropColumn(
            name: "AttemptEndedAt",
            schema: "payments",
            table: "PaymentOrders");

        migrationBuilder.DropColumn(
            name: "EndedAttempt",
            schema: "payments",
            table: "PaymentOrders");
    }
}
