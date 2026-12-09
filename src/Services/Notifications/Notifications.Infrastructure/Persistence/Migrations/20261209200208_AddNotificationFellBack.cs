using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Adds the column a handed-on text is marked by, and both claims' lanes to their indexes (ADR-296).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): it never names the column, every row it writes takes the
/// default, the first provider's, and each index keeps its name, filter and the columns that version reads.
/// </remarks>
public partial class AddNotificationFellBack : Migration
{
    // Fields, for CA1861.
    private static readonly string[] LaneIncluded = ["NextAttemptAt", "LockedUntil", "Channel", "FellBack"];
    private static readonly string[] FormerSendIncluded = ["NextAttemptAt", "LockedUntil", "Channel"];
    private static readonly string[] FormerReceiptIncluded = ["NextAttemptAt", "LockedUntil"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "FellBack",
            schema: "notifications",
            table: "NotificationLog",
            type: "bit",
            nullable: false,
            defaultValue: false);

        Claim(migrationBuilder, "IX_NotificationLog_SendClaim", "Pending", LaneIncluded);
        Claim(migrationBuilder, "IX_NotificationLog_ReceiptClaim", "Accepted", LaneIncluded);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        Claim(migrationBuilder, "IX_NotificationLog_SendClaim", "Pending", FormerSendIncluded);
        Claim(migrationBuilder, "IX_NotificationLog_ReceiptClaim", "Accepted", FormerReceiptIncluded);

        migrationBuilder.DropColumn(
            name: "FellBack",
            schema: "notifications",
            table: "NotificationLog");
    }

    private static void Claim(MigrationBuilder migrationBuilder, string name, string status, string[] included)
    {
        migrationBuilder.DropIndex(
            name: name,
            schema: "notifications",
            table: "NotificationLog");

        migrationBuilder.CreateIndex(
            name: name,
            schema: "notifications",
            table: "NotificationLog",
            column: "NotificationId",
            filter: $"[Status] = '{status}'")
            .Annotation("SqlServer:Include", included);
    }
}
