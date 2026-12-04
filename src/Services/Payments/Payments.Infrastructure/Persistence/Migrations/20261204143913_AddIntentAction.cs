using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>Keeps what a pending intent's provider asks of the customer (ADR-235).</summary>
/// <remarks>All three are null but while an intent waits on its customer; the version before reads past them.</remarks>
public partial class AddIntentAction : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ActionKind",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(16)",
            unicode: false,
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ActionValue",
            schema: "payments",
            table: "PaymentIntents",
            type: "nvarchar(2048)",
            maxLength: 2048,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ActionExpiresAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ActionExpiresAt", schema: "payments", table: "PaymentIntents");
        migrationBuilder.DropColumn(name: "ActionValue", schema: "payments", table: "PaymentIntents");
        migrationBuilder.DropColumn(name: "ActionKind", schema: "payments", table: "PaymentIntents");
    }
}
