using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Adds the column a text handed to the second SMS provider is marked by (ADR-295).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): it never names the column, and every row it writes takes the
/// default, the first provider's.
/// </remarks>
public partial class AddNotificationFellBack : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "FellBack",
            schema: "notifications",
            table: "NotificationLog",
            type: "bit",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "FellBack",
            schema: "notifications",
            table: "NotificationLog");
    }
}
