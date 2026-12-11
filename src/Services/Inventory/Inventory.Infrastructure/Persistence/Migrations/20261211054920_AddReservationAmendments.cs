using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>The amendment's revision and shortfalls, generated from <see cref="ReservationConfiguration"/>.</summary>
public partial class AddReservationAmendments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Revision",
            schema: "inventory",
            table: "Reservations",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "ReservationShortfalls",
            schema: "inventory",
            columns: table => new
            {
                Revision = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(19,3)", precision: 19, scale: 3, nullable: false),
                Counted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReservationShortfalls", x => new { x.OrderId, x.Revision, x.ProductId });
                table.ForeignKey(
                    name: "FK_ReservationShortfalls_Reservations_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "inventory",
                    principalTable: "Reservations",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ReservationShortfalls",
            schema: "inventory");

        migrationBuilder.DropColumn(
            name: "Revision",
            schema: "inventory",
            table: "Reservations");
    }
}
