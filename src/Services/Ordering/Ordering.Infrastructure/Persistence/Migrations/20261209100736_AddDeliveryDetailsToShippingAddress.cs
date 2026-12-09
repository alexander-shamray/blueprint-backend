using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>An order's address carries its delivery details and coordinates (ADR-286).</summary>
/// <remarks>
/// Every column is nullable or has a default, so the version before still inserts an order (§7.4); its erasure leaves
/// the new columns, which ADR-286's release order answers.
/// </remarks>
public partial class AddDeliveryDetailsToShippingAddress : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ShipToApartment",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ShipToCourierComment",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ShipToEntrance",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ShipToEntryCode",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ShipToFloor",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "ShipToLatitude",
            schema: "ordering",
            table: "Orders",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "ShipToLeaveAtDoor",
            schema: "ordering",
            table: "Orders",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "ShipToLongitude",
            schema: "ordering",
            table: "Orders",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Orders_ShipToCoordinates",
            schema: "ordering",
            table: "Orders",
            sql: "([ShipToLatitude] IS NULL AND [ShipToLongitude] IS NULL) OR " +
                "([ShipToLatitude] IS NOT NULL AND [ShipToLongitude] IS NOT NULL)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Orders_ShipToCoordinates",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToApartment",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToCourierComment",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToEntrance",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToEntryCode",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToFloor",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToLatitude",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToLeaveAtDoor",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShipToLongitude",
            schema: "ordering",
            table: "Orders");
    }
}
