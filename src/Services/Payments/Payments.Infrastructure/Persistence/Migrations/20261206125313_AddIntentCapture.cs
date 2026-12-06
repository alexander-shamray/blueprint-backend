using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>What a capture took and when, and a capture refused for good with its reason (ADR-257).</summary>
/// <remarks>
/// Additive and nullable, so the version before (§7.4) writes none of the four. It cannot read the status the new
/// one writes beside them, which is why ADR-257 makes this release as ADR-235's was made.
/// </remarks>
public partial class AddIntentCapture : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "CapturedAmount",
            schema: "payments",
            table: "PaymentIntents",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CapturedAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CaptureFailedAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CaptureFailureReason",
            schema: "payments",
            table: "PaymentIntents",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CaptureFailureReason",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "CaptureFailedAt",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "CapturedAt",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "CapturedAmount",
            schema: "payments",
            table: "PaymentIntents");
    }
}
