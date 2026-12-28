using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>How long an order's prices are held, until when, and which payment is asked for.</summary>
/// <remarks>Additive, nullable or defaulted, so the version before reads and writes the table as it did (§7.4).
/// </remarks>
public partial class AddOrderPriceHold : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PaymentAttempt",
            schema: "ordering",
            table: "Orders",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceHeldUntil",
            schema: "ordering",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceLimit",
            schema: "ordering",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "PriceWindow",
            schema: "ordering",
            table: "Orders",
            type: "bigint",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PaymentAttempt",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PriceHeldUntil",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PriceLimit",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PriceWindow",
            schema: "ordering",
            table: "Orders");
    }
}
