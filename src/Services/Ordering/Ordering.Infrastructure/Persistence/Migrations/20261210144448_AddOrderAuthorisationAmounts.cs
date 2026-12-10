using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>An order's amount to authorise and amount held, each line's upper bound, and the saga's ask (ADR-315).
/// </summary>
/// <remarks>
/// Nullable, with no backfill: every row before them was placed when each tolerance was zero (ADR-311), so the
/// readers take the total, the quantity and the saga's total for a null, and the release beside this inserts one.
/// </remarks>
public partial class AddOrderAuthorisationAmounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "AuthorisationAmount",
            schema: "ordering",
            table: "Orders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "HeldAmount",
            schema: "ordering",
            table: "Orders",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "UpperBound",
            schema: "ordering",
            table: "OrderLines",
            type: "decimal(19,3)",
            precision: 19,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "AuthorisationAmount",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AuthorisationAmount",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "HeldAmount",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "UpperBound",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "AuthorisationAmount",
            schema: "ordering",
            table: "OrderFulfilmentStates");
    }
}
