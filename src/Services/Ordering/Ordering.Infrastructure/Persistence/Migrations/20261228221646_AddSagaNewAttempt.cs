using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The timer and its instant for each wait a changed price adds (§9.6).</summary>
/// <remarks>Additive and nullable, so the version before reads and writes the table as it did (§7.4).</remarks>
public partial class AddSagaNewAttempt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PaymentEndTimeoutTokenId",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaymentEndWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "PriceTimeoutTokenId",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PaymentEndTimeoutTokenId",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PaymentEndWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PriceTimeoutTokenId",
            schema: "ordering",
            table: "OrderFulfilmentStates");

        migrationBuilder.DropColumn(
            name: "PriceWaitEndsAt",
            schema: "ordering",
            table: "OrderFulfilmentStates");
    }
}
