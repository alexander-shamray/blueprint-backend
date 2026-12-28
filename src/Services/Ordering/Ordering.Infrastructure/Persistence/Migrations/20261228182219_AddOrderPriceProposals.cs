using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The new prices put to the customer of an unpaid order, each kept with how it ended.</summary>
/// <remarks>A new table, so the version before reads and writes every other one as it did (§7.4).</remarks>
public partial class AddOrderPriceProposals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OrderPriceProposals",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Attempt = table.Column<int>(type: "int", nullable: false),
                State = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Total = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                AuthorisationAmount = table.Column<decimal>(
                    type: "decimal(19,4)",
                    precision: 19,
                    scale: 4,
                    nullable: false),
                ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderPriceProposals", x => new { x.OrderId, x.Id });
                table.ForeignKey(
                    name: "FK_OrderPriceProposals_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderPriceProposals",
            schema: "ordering");
    }
}
