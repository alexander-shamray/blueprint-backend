using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>Drops the default <see cref="AddIntentChannel"/> kept for the release before it (ADR-234).</summary>
/// <remarks>
/// Compatible with the version before (§7.4): every host since <see cref="AddIntentChannel"/> writes the channel
/// itself, and the rows already written keep theirs.
/// </remarks>
public partial class DropIntentChannelDefault : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>(
            name: "Channel",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "varchar(64)",
            oldUnicode: false,
            oldMaxLength: 64,
            oldDefaultValue: "default");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>(
            name: "Channel",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: false,
            defaultValue: "default",
            oldClrType: typeof(string),
            oldType: "varchar(64)",
            oldUnicode: false,
            oldMaxLength: 64);
}
