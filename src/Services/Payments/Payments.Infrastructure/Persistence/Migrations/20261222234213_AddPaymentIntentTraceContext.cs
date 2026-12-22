using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The trace that last made a check of each payment owed, which each check links to (§9.4).</summary>
public partial class AddPaymentIntentTraceContext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TraceParent",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(55)",
            unicode: false,
            maxLength: 55,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TraceState",
            schema: "payments",
            table: "PaymentIntents",
            type: "varchar(512)",
            unicode: false,
            maxLength: 512,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TraceParent",
            schema: "payments",
            table: "PaymentIntents");

        migrationBuilder.DropColumn(
            name: "TraceState",
            schema: "payments",
            table: "PaymentIntents");
    }
}
