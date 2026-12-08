using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Adds the number an SMS notice is sent to, beside the mailbox read with it (ADR-269).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): the column is nullable and that version names it nowhere; a
/// row it inserts holds none, which reads as never asked for.
/// </remarks>
public partial class AddContactNumber : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Number",
            schema: "notifications",
            table: "ContactRecords",
            type: "varchar(16)",
            unicode: false,
            maxLength: 16,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Number",
            schema: "notifications",
            table: "ContactRecords");
    }
}
