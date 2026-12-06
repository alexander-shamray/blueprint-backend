using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>When money reported after a cancellation was recorded as returned (ADR-255).</summary>
/// <remarks>
/// Compatible with the version before (§7.4), which never writes the column. A payment it reports as late while
/// both run owes no check, and stays with the review that report raises, as before this.
/// </remarks>
public partial class AddIntentLateReturn : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaidAfterCancellationReturnedAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PaidAfterCancellationReturnedAt",
            schema: "payments",
            table: "PaymentIntents");
    }
}
