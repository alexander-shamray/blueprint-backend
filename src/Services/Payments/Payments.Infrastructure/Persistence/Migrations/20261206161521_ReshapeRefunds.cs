using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>A refund is keyed by its own id and has a kind, a status, a reason and a settlement (ADR-258).</summary>
/// <remarks>
/// In place: the row an order had is its void, or the refund of its captured money, already succeeded. The
/// version before (§7.4) still reads <c>OrderId</c>, <c>Reference</c> and <c>VoidedAt</c>; it cannot insert, which
/// is why ADR-258 makes this release as ADR-235's was made.
/// </remarks>
public partial class ReshapeRefunds : Migration
{
    // RefundRequest.CancellationRefundId, in SQL: the order's sixteen bytes XOR the mask, eight at a time.
    private const string Fill =
        """
        UPDATE r
        SET
            Kind      = CASE WHEN i.Status = 'Captured' THEN 'Refund' ELSE 'Void' END,
            Status    = 'Succeeded',
            Reason    = N'order_cancelled',
            SettledAt = r.VoidedAt,
            RefundId  = CASE
                WHEN i.Status = 'Captured' THEN CAST(
                    CAST(CAST(SUBSTRING(CAST(r.OrderId AS binary(16)), 1, 8) AS bigint)
                        ^ CAST(0x63616E63656C6C65 AS bigint) AS binary(8))
                    + CAST(CAST(SUBSTRING(CAST(r.OrderId AS binary(16)), 9, 8) AS bigint)
                        ^ CAST(0x642D726566756E64 AS bigint) AS binary(8))
                    AS uniqueidentifier)
                ELSE r.OrderId
            END
        FROM payments.Refunds r
        LEFT JOIN payments.PaymentIntents i
            ON i.OrderId = r.OrderId;
        """;

    // The key before holds one row an order: its void, else the first refund that succeeded. The rest go.
    private const string Narrow =
        """
        DELETE r
        FROM payments.Refunds r
        WHERE r.Status <> 'Succeeded'
            OR EXISTS (
                SELECT 1
                FROM payments.Refunds k
                WHERE k.OrderId = r.OrderId
                    AND k.Status = 'Succeeded'
                    AND (k.VoidedAt < r.VoidedAt OR (k.VoidedAt = r.VoidedAt AND k.RefundId < r.RefundId)));
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RefundId",
            schema: "payments",
            table: "Refunds",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Kind",
            schema: "payments",
            table: "Refunds",
            type: "varchar(8)",
            unicode: false,
            maxLength: 8,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Status",
            schema: "payments",
            table: "Refunds",
            type: "varchar(16)",
            unicode: false,
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Reason",
            schema: "payments",
            table: "Refunds",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SettledAt",
            schema: "payments",
            table: "Refunds",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "FailureReason",
            schema: "payments",
            table: "Refunds",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.Sql(Fill);

        // No default: a row the version before inserts would be a void whatever it was, so it is refused instead.
        migrationBuilder.AlterColumn<Guid>(
            name: "RefundId",
            schema: "payments",
            table: "Refunds",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Kind",
            schema: "payments",
            table: "Refunds",
            type: "varchar(8)",
            unicode: false,
            maxLength: 8,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "varchar(8)",
            oldUnicode: false,
            oldMaxLength: 8,
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Status",
            schema: "payments",
            table: "Refunds",
            type: "varchar(16)",
            unicode: false,
            maxLength: 16,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "varchar(16)",
            oldUnicode: false,
            oldMaxLength: 16,
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Reason",
            schema: "payments",
            table: "Refunds",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(100)",
            oldMaxLength: 100,
            oldNullable: true);

        migrationBuilder.DropPrimaryKey(
            name: "PK_Refunds",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.AddPrimaryKey(
            name: "PK_Refunds",
            schema: "payments",
            table: "Refunds",
            column: "RefundId");

        migrationBuilder.CreateIndex(
            name: "IX_Refunds_OrderId",
            schema: "payments",
            table: "Refunds",
            column: "OrderId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(Narrow);

        migrationBuilder.DropIndex(
            name: "IX_Refunds_OrderId",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropPrimaryKey(
            name: "PK_Refunds",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "FailureReason",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "SettledAt",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "Reason",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "Status",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "Kind",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.DropColumn(
            name: "RefundId",
            schema: "payments",
            table: "Refunds");

        migrationBuilder.AddPrimaryKey(
            name: "PK_Refunds",
            schema: "payments",
            table: "Refunds",
            column: "OrderId");
    }
}
