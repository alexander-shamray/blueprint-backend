using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The unreported payments on delivery by when each was opened, which the overdue gauge counts.</summary>
/// <remarks>ADR-281. Compatible with the version before (§7.4): an index, which changes no row.</remarks>
public partial class AddOnDeliveryIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_PaymentIntents_OnDelivery",
            schema: "payments",
            table: "PaymentIntents",
            column: "CreatedAt",
            filter: "[Status] = N'OnDelivery' AND [CaptureFailedAt] IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PaymentIntents_OnDelivery",
            schema: "payments",
            table: "PaymentIntents");
    }
}
