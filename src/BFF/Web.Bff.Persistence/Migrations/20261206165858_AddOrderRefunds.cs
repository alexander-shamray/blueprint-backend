// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps each of its refunds, and its refunded amount is their sum (ADR-258).</summary>
/// <remarks>
/// Additive: the version before reads and writes <c>bff.Orders</c> as it did (§7.4), and the refund it wrote
/// there is kept here under its order's id, as the projection keeps one it meets later. Down leaves the sums.
/// </remarks>
public partial class AddOrderRefunds : Migration
{
    private const string Backfill =
        """
        INSERT INTO bff.OrderRefunds (OrderId, RefundId, Amount, RefundedAt)
        SELECT o.OrderId, o.OrderId, o.RefundedAmount, o.RefundedAt
        FROM bff.Orders o
        WHERE o.RefundedAt IS NOT NULL;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OrderRefunds",
            schema: "bff",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                RefundedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderRefunds", x => new { x.OrderId, x.RefundId });
                table.ForeignKey(
                    name: "FK_OrderRefunds_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "bff",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.Sql(Backfill);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderRefunds",
            schema: "bff");
    }
}
