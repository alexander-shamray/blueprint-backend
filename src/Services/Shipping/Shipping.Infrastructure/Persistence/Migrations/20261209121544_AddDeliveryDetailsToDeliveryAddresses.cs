using Microsoft.EntityFrameworkCore.Migrations;

namespace Shipping.Infrastructure.Persistence.Migrations;

/// <summary>A delivery address's copy carries the order's delivery details and coordinates (ADR-290).</summary>
/// <remarks>
/// Every column is nullable or has a default, so the version before still saves an address (§7.4), and an erasure
/// deletes the row with them in it on either version.
/// </remarks>
public partial class AddDeliveryDetailsToDeliveryAddresses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Apartment",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CourierComment",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Entrance",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EntryCode",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Floor",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "Latitude",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "LeaveAtDoor",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "Longitude",
            schema: "shipping",
            table: "DeliveryAddresses",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_DeliveryAddresses_Coordinates",
            schema: "shipping",
            table: "DeliveryAddresses",
            sql: "([Latitude] IS NULL AND [Longitude] IS NULL) OR " +
            "([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_DeliveryAddresses_Coordinates",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "Apartment",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "CourierComment",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "Entrance",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "EntryCode",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "Floor",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "Latitude",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "LeaveAtDoor",
            schema: "shipping",
            table: "DeliveryAddresses");

        migrationBuilder.DropColumn(
            name: "Longitude",
            schema: "shipping",
            table: "DeliveryAddresses");
    }
}
