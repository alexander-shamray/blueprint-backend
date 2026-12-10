using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Lets a contact row hold no mailbox, for a customer found by a proved number alone (ADR-313).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): it writes no such row, and its mail channel ends a notice for
/// one it reads undeliverable as <c>not_a_mailbox</c>, the outcome this version gives under its own reason.
/// </remarks>
public partial class ContactWithoutMailbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>(
            name: "Email",
            schema: "notifications",
            table: "ContactRecords",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(255)",
            oldMaxLength: 255);

    // A row is a copy of the owner's answer, so one the column cannot hold is dropped and read again (ADR-052).
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM notifications.ContactRecords WHERE Email IS NULL;");

        migrationBuilder.AlterColumn<string>(
            name: "Email",
            schema: "notifications",
            table: "ContactRecords",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(255)",
            oldMaxLength: 255,
            oldNullable: true);
    }
}
