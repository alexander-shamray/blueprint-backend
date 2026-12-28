using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What the saga keeps of an order's held price, and the instant its payment wait ends at.</summary>
/// <remarks>Additive, nullable or defaulted, so the version before reads and writes the table as it did (§7.4).
/// </remarks>
public partial class AddSagaPriceHold : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PaymentAttempt",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaymentWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "PriceCheckPending",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceHeldUntil",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceLimit",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PaymentAttempt",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PaymentWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PriceCheckPending",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PriceHeldUntil",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PriceLimit",
            schema: "ordering",
            table: "OrderFulfilmentStates");
    }
}
