using Microsoft.EntityFrameworkCore.Migrations;

namespace Exchange.Infrastructure.Persistence.Migrations;

/// <summary>
/// The orders whose sale the source is told of, their documents, and each location's numbers and turn to send (ADR-370).
/// </summary>
public partial class AddSales : Migration
{
    private static readonly string[] NumberKey = ["LocationId", "Number"];
    private static readonly string[] RefusalOrder = ["WrittenAt", "DocumentId"];
    private static readonly string[] StatusOrder = ["LocationId", "NextStatusAt"];
    private static readonly string[] SettledColumns = ["State", "ClosedAt", "OrderId"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SaleLanes",
            schema: "exchange",
            columns: table => new
            {
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                LastNumber = table.Column<long>(type: "bigint", nullable: false),
                CountedThrough = table.Column<long>(type: "bigint", nullable: false),
                Attempts = table.Column<int>(type: "int", nullable: false),
                NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LockedUntil = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                FailingSince = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SaleLanes", x => x.LocationId);
            });

        migrationBuilder.CreateTable(
            name: "SaleOrders",
            schema: "exchange",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PackedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                DeliveredAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                CancelledAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                Packed = table.Column<string>(type: "nvarchar(max)", nullable: true),
                AwaitsDocuments = table.Column<bool>(type: "bit", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SaleOrders", x => x.OrderId);
            });

        migrationBuilder.CreateTable(
            name: "SaleDocuments",
            schema: "exchange",
            columns: table => new
            {
                DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<long>(type: "bigint", nullable: false),
                Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                State = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                WrittenAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                RefusalReason = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                RefusalMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                ReplacedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                SettledAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                NextStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                NextStatusAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                StatusThrough = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SaleDocuments", x => x.DocumentId);
                table.ForeignKey(
                    name: "FK_SaleDocuments_SaleOrders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "exchange",
                    principalTable: "SaleOrders",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_KnownProducts_ProductId",
            schema: "exchange",
            table: "KnownProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_LocationId_Number",
            schema: "exchange",
            table: "SaleDocuments",
            columns: NumberKey,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_OrderId",
            schema: "exchange",
            table: "SaleDocuments",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_Queued",
            schema: "exchange",
            table: "SaleDocuments",
            columns: NumberKey,
            filter: "[State] = N'Queued'");

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_Refusal",
            schema: "exchange",
            table: "SaleDocuments",
            columns: RefusalOrder,
            filter: "[RefusalReason] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_StatusOwed",
            schema: "exchange",
            table: "SaleDocuments",
            columns: StatusOrder,
            filter: "[NextStatus] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_SaleDocuments_Unsettled",
            schema: "exchange",
            table: "SaleDocuments",
            columns: NumberKey,
            filter: "[SettledAt] IS NULL")
            .Annotation("SqlServer:Include", SettledColumns);

        migrationBuilder.CreateIndex(
            name: "IX_SaleOrders_PackedAt",
            schema: "exchange",
            table: "SaleOrders",
            column: "PackedAt",
            filter: "[AwaitsDocuments] = 1");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SaleDocuments",
            schema: "exchange");

        migrationBuilder.DropTable(
            name: "SaleLanes",
            schema: "exchange");

        migrationBuilder.DropTable(
            name: "SaleOrders",
            schema: "exchange");

        migrationBuilder.DropIndex(
            name: "IX_KnownProducts_ProductId",
            schema: "exchange",
            table: "KnownProducts");
    }
}
