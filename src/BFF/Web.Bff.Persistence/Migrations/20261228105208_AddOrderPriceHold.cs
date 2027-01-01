// Removed with: Ordering
using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>An order keeps until when its price is held, its last re-pricing and each price put to its buyer, and its
/// payment action the attempt that asked for it (ADR-416).</summary>
/// <remarks>Additive, each new column nullable or defaulted, so the version before reads and writes the table as it did
/// (§7.4).</remarks>
public partial class AddOrderPriceHold : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PaymentActionAttempt",
            schema: "bff",
            table: "Orders",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PriceHeldUntil",
            schema: "bff",
            table: "Orders",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PricedAttempt",
            schema: "bff",
            table: "Orders",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<string>(
            name: "Repricing",
            schema: "bff",
            table: "Orders",
            type: "nvarchar(max)",
            maxLength: 400,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "OrderPriceProposals",
            schema: "bff",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProposalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Attempt = table.Column<int>(type: "int", nullable: true),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                HeldTotalAmount = table.Column<decimal>(
                    type: "decimal(19,4)",
                    precision: 19,
                    scale: 4,
                    nullable: true),
                TotalAmount = table.Column<decimal>(
                    type: "decimal(19,4)",
                    precision: 19,
                    scale: 4,
                    nullable: true),
                HeldAuthorisationAmount = table.Column<decimal>(
                    type: "decimal(19,4)",
                    precision: 19,
                    scale: 4,
                    nullable: true),
                AuthorisationAmount = table.Column<decimal>(
                    type: "decimal(19,4)",
                    precision: 19,
                    scale: 4,
                    nullable: true),
                Lines = table.Column<string>(type: "nvarchar(max)", maxLength: 400, nullable: true),
                ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                Outcome = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderPriceProposals", x => new { x.OrderId, x.ProposalId });
                table.CheckConstraint(
                    "CK_OrderPriceProposals_Proposed",
                    "([ProposedAt] IS NULL AND [ExpiresAt] IS NULL AND [Attempt] IS NULL AND " +
                    "[Currency] IS NULL AND [HeldTotalAmount] IS NULL AND [TotalAmount] IS NULL AND " +
                    "[HeldAuthorisationAmount] IS NULL AND [AuthorisationAmount] IS NULL AND [Lines] IS NULL) OR " +
                    "([ProposedAt] IS NOT NULL AND [ExpiresAt] IS NOT NULL AND [Attempt] IS NOT NULL AND " +
                    "[Currency] IS NOT NULL AND [HeldTotalAmount] IS NOT NULL AND [TotalAmount] IS NOT NULL AND " +
                    "[HeldAuthorisationAmount] IS NOT NULL AND [AuthorisationAmount] IS NOT NULL AND " +
                    "[Lines] IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_OrderPriceProposals_Orders_OrderId",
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
            name: "OrderPriceProposals",
            schema: "bff");

        migrationBuilder.DropColumn(
            name: "PaymentActionAttempt",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PriceHeldUntil",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PricedAttempt",
            schema: "bff",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Repricing",
            schema: "bff",
            table: "Orders");
    }
}
