using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>What a fiscal channel answered for a receipt, the payments behind it, and the issuing worker's own
/// columns (ADR-357).</summary>
/// <remarks>Compatible with the version before (§7.4): it names none of these, and the two that are not null have a
/// default. No backfill of the payments, since no environment runs this service yet (ADR-354).</remarks>
public partial class AddReceiptOutcomes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Attempts",
            schema: "receipts",
            table: "Receipts",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "EndedAt",
            schema: "receipts",
            table: "Receipts",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "FirstAskedAt",
            schema: "receipts",
            table: "Receipts",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "FiscalReference",
            schema: "receipts",
            table: "Receipts",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "IssuedAt",
            schema: "receipts",
            table: "Receipts",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LockedUntil",
            schema: "receipts",
            table: "Receipts",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "NextAttemptAt",
            schema: "receipts",
            table: "Receipts",
            type: "datetimeoffset(7)",
            nullable: false,
            defaultValueSql: "SYSDATETIMEOFFSET()");

        migrationBuilder.AddColumn<string>(
            name: "RefusalReason",
            schema: "receipts",
            table: "Receipts",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TraceParent",
            schema: "receipts",
            table: "Receipts",
            type: "varchar(55)",
            unicode: false,
            maxLength: 55,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TraceState",
            schema: "receipts",
            table: "Receipts",
            type: "varchar(512)",
            unicode: false,
            maxLength: 512,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "VerificationCode",
            schema: "receipts",
            table: "Receipts",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "VerificationUrl",
            schema: "receipts",
            table: "Receipts",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ReceiptPayments",
            schema: "receipts",
            columns: table => new
            {
                Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ReceiptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReceiptPayments", x => new { x.ReceiptId, x.Reference });
                table.ForeignKey(
                    name: "FK_ReceiptPayments_Receipts_ReceiptId",
                    column: x => x.ReceiptId,
                    principalSchema: "receipts",
                    principalTable: "Receipts",
                    principalColumn: "ReceiptId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Receipts_NextAttemptAt",
            schema: "receipts",
            table: "Receipts",
            column: "NextAttemptAt",
            filter: "[State] = N'Pending'");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ReceiptPayments",
            schema: "receipts");

        migrationBuilder.DropIndex(
            name: "IX_Receipts_NextAttemptAt",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "Attempts",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "EndedAt",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "FirstAskedAt",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "FiscalReference",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "IssuedAt",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "LockedUntil",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "NextAttemptAt",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "RefusalReason",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "TraceParent",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "TraceState",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "VerificationCode",
            schema: "receipts",
            table: "Receipts");

        migrationBuilder.DropColumn(
            name: "VerificationUrl",
            schema: "receipts",
            table: "Receipts");
    }
}
