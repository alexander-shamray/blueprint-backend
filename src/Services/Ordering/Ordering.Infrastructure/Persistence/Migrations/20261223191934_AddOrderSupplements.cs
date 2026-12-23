using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The payment an accepted proposal waits for, and which of an order's facts were counted (ADR-374).</summary>
/// <remarks>Additive, the columns nullable, so the version before reads and writes each table as it did (§7.4). It
/// knows neither state a supplement brings, which is why none is asked for until every replica does (ADR-374).
/// </remarks>
public partial class AddOrderSupplements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AcceptedAt",
            schema: "ordering",
            table: "OrderAmendmentProposals",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "SupplementAmount",
            schema: "ordering",
            table: "OrderAmendmentProposals",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SupplementSequence",
            schema: "ordering",
            table: "OrderAmendmentProposals",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaymentExpiresAt",
            schema: "ordering",
            table: "OrderAmendmentProposals",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "OrderCountedFacts",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Fact = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_OrderCountedFacts", x => new { x.OrderId, x.Fact }));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The version before reads neither state, and would fail on every order that holds one.
        migrationBuilder.Sql(
            """
            UPDATE ordering.OrderAmendmentProposals
            SET
                State    = N'Expired',
                ClosedAt = COALESCE(ClosedAt, SYSDATETIMEOFFSET())
            WHERE State IN (N'AwaitingPayment', N'Unpaid');
            """);

        migrationBuilder.DropTable(
            name: "OrderCountedFacts",
            schema: "ordering");

        migrationBuilder.DropColumn(
            name: "AcceptedAt",
            schema: "ordering",
            table: "OrderAmendmentProposals");

        migrationBuilder.DropColumn(
            name: "SupplementAmount",
            schema: "ordering",
            table: "OrderAmendmentProposals");

        migrationBuilder.DropColumn(
            name: "SupplementSequence",
            schema: "ordering",
            table: "OrderAmendmentProposals");

        migrationBuilder.DropColumn(
            name: "PaymentExpiresAt",
            schema: "ordering",
            table: "OrderAmendmentProposals");
    }
}
