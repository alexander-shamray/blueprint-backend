using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>Records the channel each payment intent was opened on (ADR-234).</summary>
/// <remarks>
/// Compatible with the version before (§7.4) only while the default below stands, so a host of that version can
/// still insert; <see cref="DropIntentChannelDefault"/> drops it in the release after.
/// </remarks>
public partial class AddIntentChannel : Migration
{
    // Every intent before channels was opened on the one provider, which the reference names "default".
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "Channel",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: false,
            defaultValue: "default");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "Channel",
            schema: "payments",
            table: "PaymentIntents");
}
