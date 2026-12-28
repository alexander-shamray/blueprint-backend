using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>How what an answer to Start held was given back, so a late report of it is no new money (ADR-241).</summary>
/// <remarks>Compatible with the version before (§7.4), which never writes the column: null reads as it did.</remarks>
public partial class AddIntentUndoneStart : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "UndoneStart",
            schema: "payments",
            table: "PaymentIntents",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "UndoneStart",
            schema: "payments",
            table: "PaymentIntents");
    }
}
