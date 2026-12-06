using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>When an intent is next checked with its provider, and the reconciliation loop's claim (ADR-252).</summary>
/// <remarks>
/// Compatible with the version before (§7.4): it writes none of the four columns, so an intent it opens while both
/// run owes no check and waits on its notification, as every intent did before this.
/// </remarks>
public partial class AddIntentCheckSchedule : Migration
{
    private static readonly string[] ClaimIncludes = ["LockedUntil"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CheckAttempts",
            schema: "payments",
            table: "PaymentIntents",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LockedUntil",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "NextCheckAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaidAfterCancellationReportedAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);

        // The payments already waiting are the ones the loop exists for, with those a cancellation ended within
        // ReconciliationOptions' default grace and a provider may still hold; a settled one owes nothing.
        migrationBuilder.Sql(
            """
            UPDATE payments.PaymentIntents
            SET    NextCheckAt = CreatedAt
            WHERE  Status = 'Pending'
                OR (Status = 'Cancelled'
                    AND Reference IS NOT NULL
                    AND CreatedAt > DATEADD(hour, -24, SYSDATETIMEOFFSET()));
            """);

        migrationBuilder.CreateIndex(
            name: "IX_PaymentIntents_NextCheckAt",
            schema: "payments",
            table: "PaymentIntents",
            column: "NextCheckAt",
            filter: "[NextCheckAt] IS NOT NULL")
            .Annotation("SqlServer:Include", ClaimIncludes);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PaymentIntents_NextCheckAt",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "CheckAttempts",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "LockedUntil",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "NextCheckAt",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "PaidAfterCancellationReportedAt",
            schema: "payments",
            table: "PaymentIntents");
    }
}
