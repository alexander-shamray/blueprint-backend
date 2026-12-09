using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Adds the index the SMS status reads claim accepted texts by (ADR-294).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): it writes no accepted row and names the index nowhere, and the
/// filter matches none of its rows.
/// </remarks>
public partial class AddReceiptClaimIndex : Migration
{
    // A field, for CA1861.
    private static readonly string[] ClaimIncluded = ["NextAttemptAt", "LockedUntil"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_NotificationLog_ReceiptClaim",
            schema: "notifications",
            table: "NotificationLog",
            column: "NotificationId",
            filter: "[Status] = 'Accepted'")
            .Annotation("SqlServer:Include", ClaimIncluded);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NotificationLog_ReceiptClaim",
            schema: "notifications",
            table: "NotificationLog");
    }
}
