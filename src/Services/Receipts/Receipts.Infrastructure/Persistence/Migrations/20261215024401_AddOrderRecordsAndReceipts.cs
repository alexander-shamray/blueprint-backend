using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>Receipts' copy of an order, and a row for each receipt that comes due (ADR-354).</summary>
/// <remarks>Compatible with the version before (§7.4): every table here is new. The unique index carries no filter,
/// so its one null refund per order is the one sale receipt.</remarks>
public partial class AddOrderRecordsAndReceipts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Orders",
            schema: "receipts",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PackedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                TotalAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                SubtotalAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                DiscountAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                ChargesAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                TaxAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                PricesIncludeTax = table.Column<bool>(type: "bit", nullable: true),
                CancelledAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                SaleDueAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Orders", x => x.OrderId);
            });

        migrationBuilder.CreateTable(
            name: "Receipts",
            schema: "receipts",
            columns: table => new
            {
                ReceiptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                RefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                State = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Receipts", x => x.ReceiptId);
            });

        migrationBuilder.CreateTable(
            name: "OrderCaptures",
            schema: "receipts",
            columns: table => new
            {
                Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                CapturedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderCaptures", x => new { x.OrderId, x.Reference });
                table.ForeignKey(
                    name: "FK_OrderCaptures_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "receipts",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OrderCharges",
            schema: "receipts",
            columns: table => new
            {
                Kind = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                DiscountAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                TaxCategory = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                TaxRate = table.Column<decimal>(type: "decimal(7,6)", precision: 7, scale: 6, nullable: false),
                TaxAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderCharges", x => new { x.OrderId, x.Kind });
                table.ForeignKey(
                    name: "FK_OrderCharges_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "receipts",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OrderLines",
            schema: "receipts",
            columns: table => new
            {
                LineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                Unit = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                DiscountAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                TaxCategory = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                TaxRate = table.Column<decimal>(type: "decimal(7,6)", precision: 7, scale: 6, nullable: true),
                TaxAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderLines", x => new { x.OrderId, x.LineId });
                table.ForeignKey(
                    name: "FK_OrderLines_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "receipts",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OrderRefunds",
            schema: "receipts",
            columns: table => new
            {
                RefundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                RefundedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Settled = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderRefunds", x => new { x.OrderId, x.RefundId });
                table.ForeignKey(
                    name: "FK_OrderRefunds_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "receipts",
                    principalTable: "Orders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Receipts_OrderId_RefundId",
            schema: "receipts",
            table: "Receipts",
            columns: ["OrderId", "RefundId"],
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderCaptures",
            schema: "receipts");

        migrationBuilder.DropTable(
            name: "OrderCharges",
            schema: "receipts");

        migrationBuilder.DropTable(
            name: "OrderLines",
            schema: "receipts");

        migrationBuilder.DropTable(
            name: "OrderRefunds",
            schema: "receipts");

        migrationBuilder.DropTable(
            name: "Receipts",
            schema: "receipts");

        migrationBuilder.DropTable(
            name: "Orders",
            schema: "receipts");
    }
}
