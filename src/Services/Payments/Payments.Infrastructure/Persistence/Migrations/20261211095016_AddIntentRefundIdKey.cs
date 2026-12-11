using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The key an amendment's refund id is derived from, drawn for each payment (ADR-324).</summary>
/// <remarks>Compatible with the version before (§7.4): the default draws a key for every row already there and for
/// each insert that names no key, so the old inserts stand.</remarks>
public partial class AddIntentRefundIdKey : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RefundIdKey",
            schema: "payments",
            table: "PaymentIntents",
            type: "uniqueidentifier",
            nullable: false,
            defaultValueSql: "NEWID()");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RefundIdKey",
            schema: "payments",
            table: "PaymentIntents");
    }
}
