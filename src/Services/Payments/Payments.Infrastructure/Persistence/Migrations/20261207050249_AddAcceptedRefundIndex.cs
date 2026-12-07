using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The accepted refunds by when each was asked for, which the overdue gauge counts (ADR-260).</summary>
/// <remarks>Compatible with the version before (§7.4): an index, which changes nothing that version writes.</remarks>
public partial class AddAcceptedRefundIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Refunds_Accepted",
            schema: "payments",
            table: "Refunds",
            column: "VoidedAt",
            filter: "[Status] = 'Accepted'");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Refunds_Accepted",
            schema: "payments",
            table: "Refunds");
    }
}
