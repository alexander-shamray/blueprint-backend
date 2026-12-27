using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>Whether a refund was saved before its provider was asked, and has no answer yet.</summary>
/// <remarks>ADR-406: the default is what the release before writes, whose rows each held an answer when saved.</remarks>
public partial class AddRefundAwaitsAnswer : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AwaitsAnswer",
            schema: "payments",
            table: "Refunds",
            type: "bit",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AwaitsAnswer",
            schema: "payments",
            table: "Refunds");
    }
}
