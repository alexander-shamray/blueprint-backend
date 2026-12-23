using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>An order may have several payments, so a payment is keyed by its order and a sequence (ADR-372).</summary>
/// <remarks>In place: every row held is an order's first. The version before inserts no sequence and takes the default
/// (§7.4).</remarks>
public partial class AddSupplementaryPayments : Migration
{
    // The key before holds an order's first payment alone, so the supplements and their refunds go.
    private const string Narrow =
        """
        DELETE FROM payments.RefundLines
        WHERE RefundId IN (SELECT RefundId FROM payments.Refunds WHERE Sequence > 0);

        DELETE FROM payments.Refunds WHERE Sequence > 0;

        DELETE FROM payments.PaymentIntents WHERE Sequence > 0;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_PaymentIntents",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.AddColumn<int>(
            name: "Sequence",
            schema: "payments",
            table: "Refunds",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Sequence",
            schema: "payments",
            table: "PaymentIntents",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddPrimaryKey(
            name: "PK_PaymentIntents",
            schema: "payments",
            table: "PaymentIntents",
            columns: ["OrderId", "Sequence"]);

        migrationBuilder.CreateTable(
            name: "PaymentSupplements",
            schema: "payments",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Sequence = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                Currency = table.Column<string>(
                    type: "char(3)",
                    unicode: false,
                    fixedLength: true,
                    maxLength: 3,
                    nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                AppliedRevision = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PaymentSupplements", x => new { x.OrderId, x.Sequence });
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(Narrow);

        migrationBuilder.DropTable(
            name: "PaymentSupplements",
            schema: "payments");

        migrationBuilder.DropPrimaryKey(
            name: "PK_PaymentIntents",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "Sequence",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "Sequence",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.AddPrimaryKey(
            name: "PK_PaymentIntents",
            schema: "payments",
            table: "PaymentIntents",
            column: "OrderId");
    }
}
