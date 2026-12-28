using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The payment attempt whose price an order's summary shows, null until one is re-priced (ADR-420).</summary>
/// <remarks>Nullable with no backfill: no order was priced again before it, and the release beside this one inserts
/// rows without it (§7.4).</remarks>
public partial class AddOrderSummaryPricedAttempt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PricedAttempt",
            schema: "ordering",
            table: "OrderSummaries",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PricedAttempt",
            schema: "ordering",
            table: "OrderSummaries");
    }
}
