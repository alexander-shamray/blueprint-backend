using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>The payment channel of each payment, the lines a refund is for, and the fiscal channel a receipt is given to
/// (ADR-363).</summary>
/// <remarks>Compatible with the version before (§7.4), which names none of these; each column is nullable.</remarks>
public partial class AddPaymentChannelAndRefundLines : Migration
{
    // Every receipt there is has one channel to go to, which the version after calls the default (ADR-363).
    private const string GiveToTheDefault = "UPDATE receipts.Receipts SET FiscalChannel = 'default';";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "FiscalChannel",
            schema: "receipts",
            table: "Receipts",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Channel",
            schema: "receipts",
            table: "ReceiptPayments",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Channel",
            schema: "receipts",
            table: "OrderRefunds",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Channel",
            schema: "receipts",
            table: "OrderCaptures",
            type: "varchar(64)",
            unicode: false,
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "OrderRefundLines",
            schema: "receipts",
            columns: table => new
            {
                LineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderRefundLines", x => new { x.OrderId, x.RefundId, x.LineId });
                table.ForeignKey(
                    name: "FK_OrderRefundLines_OrderRefunds_OrderId_RefundId",
                    columns: x => new { x.OrderId, x.RefundId },
                    principalSchema: "receipts",
                    principalTable: "OrderRefunds",
                    principalColumns: ["OrderId", "RefundId"],
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.Sql(GiveToTheDefault);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderRefundLines",
            schema: "receipts");

        migrationBuilder.DropColumn(
            name: "FiscalChannel",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "Channel",
            schema: "receipts",
            table: "ReceiptPayments");

        migrationBuilder.DropColumn(
            name: "Channel",
            schema: "receipts",
            table: "OrderRefunds");

        migrationBuilder.DropColumn(
            name: "Channel",
            schema: "receipts",
            table: "OrderCaptures");
    }
}
