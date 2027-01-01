// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>What an accepted proposal waits to be paid, and the last supplement an order was amended on (ADR-379).
/// </summary>
/// <remarks>Additive and nullable, so the version before reads and writes both tables as it did (§7.4).</remarks>
public partial class AddProposalPayments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AppliedSupplement",
            schema: "bff",
            table: "Orders",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "SupplementAmount",
            schema: "bff",
            table: "OrderProposals",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SupplementSequence",
            schema: "bff",
            table: "OrderProposals",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaymentExpiresAt",
            schema: "bff",
            table: "OrderProposals",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The version before ends a proposal as it is accepted, and would show one that was paid for as open for good.
        migrationBuilder.Sql(
            """
            UPDATE bff.OrderProposals
            SET ClosedAt = COALESCE(ClosedAt, SYSDATETIMEOFFSET())
            WHERE SupplementSequence IS NOT NULL;
            """);

        migrationBuilder.DropColumn(
            name: "AppliedSupplement",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "SupplementAmount",
            schema: "bff",
            table: "OrderProposals");

        migrationBuilder.DropColumn(
            name: "SupplementSequence",
            schema: "bff",
            table: "OrderProposals");

        migrationBuilder.DropColumn(
            name: "PaymentExpiresAt",
            schema: "bff",
            table: "OrderProposals");
    }
}
