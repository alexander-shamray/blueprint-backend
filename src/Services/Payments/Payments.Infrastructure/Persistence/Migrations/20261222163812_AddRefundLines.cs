using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The order's lines a refund is for, where its sender named them (ADR-361).</summary>
/// <remarks>Compatible with the version before (§7.4), which names the table nowhere.</remarks>
public partial class AddRefundLines : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RefundLines",
            schema: "payments",
            columns: table => new
            {
                LineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RefundLines", x => new { x.RefundId, x.LineId });
                table.ForeignKey(
                    name: "FK_RefundLines_Refunds_RefundId",
                    column: x => x.RefundId,
                    principalSchema: "payments",
                    principalTable: "Refunds",
                    principalColumn: "RefundId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RefundLines",
            schema: "payments");
    }
}
