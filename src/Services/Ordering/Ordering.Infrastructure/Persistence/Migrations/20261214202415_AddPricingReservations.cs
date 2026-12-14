using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A row for each reservation the pricing service was asked for (ADR-352).</summary>
public partial class AddPricingReservations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "PricingReservations",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                State = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                Owed = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                OwedSince = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                Attempts = table.Column<int>(type: "int", nullable: false),
                NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LockedUntil = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_PricingReservations", x => x.OrderId));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(
            name: "PricingReservations",
            schema: "ordering");
}
