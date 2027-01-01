// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>The amendments put to an order's customer, which the detail shows while one is open (ADR-335).</summary>
/// <remarks>A new table, so the version before reads and writes every other one as it did (§7.4).</remarks>
public partial class AddOrderProposals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OrderProposals",
            schema: "bff",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProposalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                TotalAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                Lines = table.Column<string>(type: "nvarchar(max)", maxLength: 400, nullable: true),
                ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderProposals", x => new { x.OrderId, x.ProposalId });
                table.CheckConstraint(
                    "CK_OrderProposals_Proposed",
                    "([ProposedAt] IS NULL AND [ExpiresAt] IS NULL AND [Currency] IS NULL AND [TotalAmount] IS NULL " +
                    "AND [Lines] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ExpiresAt] IS NOT NULL AND " +
                    "[Currency] IS NOT NULL AND [TotalAmount] IS NOT NULL AND [Lines] IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_OrderProposals_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "bff",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderProposals",
            schema: "bff");
    }
}
