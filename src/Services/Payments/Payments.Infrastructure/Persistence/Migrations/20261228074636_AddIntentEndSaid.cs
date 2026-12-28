using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>When an ended attempt was said to have ended, after which its checks go on (ADR-253).</summary>
/// <remarks>Compatible with the version before (§7.4), which ends no attempt and never writes the column.</remarks>
public partial class AddIntentEndSaid : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "EndSaidAt",
            schema: "payments",
            table: "PaymentIntents",
            type: "datetimeoffset(7)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "EndSaidAt",
            schema: "payments",
            table: "PaymentIntents");
    }
}
