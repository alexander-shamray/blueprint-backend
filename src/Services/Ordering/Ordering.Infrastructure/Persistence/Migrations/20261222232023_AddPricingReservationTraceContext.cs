using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>The trace that opened each reservation, which the call that ends it joins (§9.4).</summary>
public partial class AddPricingReservationTraceContext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TraceParent",
            schema: "ordering",
            table: "PricingReservations",
            type: "varchar(55)",
            unicode: false,
            maxLength: 55,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TraceState",
            schema: "ordering",
            table: "PricingReservations",
            type: "varchar(512)",
            unicode: false,
            maxLength: 512,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TraceParent",
            schema: "ordering",
            table: "PricingReservations");

        migrationBuilder.DropColumn(
            name: "TraceState",
            schema: "ordering",
            table: "PricingReservations");
    }
}
