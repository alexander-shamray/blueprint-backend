using Microsoft.EntityFrameworkCore.Migrations;

namespace Web.Bff.Persistence.Migrations;

/// <summary>A customer keeps several saved addresses, each with its delivery details (ADR-272).</summary>
/// <remarks>
/// Every column is nullable or has a default, so the version before writes the one row it knows (§7.4). Down keeps
/// one address of each customer, the singular route's or else the latest saved.
/// </remarks>
public partial class AddAddressBook : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_SavedAddresses",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.AddColumn<Guid>(
            name: "AddressId",
            schema: "bff",
            table: "SavedAddresses",
            type: "uniqueidentifier",
            nullable: false,
            defaultValue: Guid.Empty);

        migrationBuilder.AddColumn<string>(
            name: "Apartment",
            schema: "bff",
            table: "SavedAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Entrance",
            schema: "bff",
            table: "SavedAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Floor",
            schema: "bff",
            table: "SavedAddresses",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EntryCode",
            schema: "bff",
            table: "SavedAddresses",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CourierComment",
            schema: "bff",
            table: "SavedAddresses",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "LeaveAtDoor",
            schema: "bff",
            table: "SavedAddresses",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "Latitude",
            schema: "bff",
            table: "SavedAddresses",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "Longitude",
            schema: "bff",
            table: "SavedAddresses",
            type: "decimal(9,6)",
            precision: 9,
            scale: 6,
            nullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_SavedAddresses",
            schema: "bff",
            table: "SavedAddresses",
            columns: ["CustomerId", "AddressId"]);

        migrationBuilder.AddCheckConstraint(
            name: "CK_SavedAddresses_Coordinates",
            schema: "bff",
            table: "SavedAddresses",
            sql: "([Latitude] IS NULL AND [Longitude] IS NULL) OR " +
                "([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            WITH Ranked AS (
                SELECT Place = ROW_NUMBER() OVER (
                    PARTITION BY CustomerId
                    ORDER BY IIF(AddressId = '00000000-0000-0000-0000-000000000000', 0, 1), SavedAt DESC, AddressId)
                FROM bff.SavedAddresses)
            DELETE FROM Ranked WHERE Place > 1;
            """);

        migrationBuilder.DropPrimaryKey(
            name: "PK_SavedAddresses",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropCheckConstraint(
            name: "CK_SavedAddresses_Coordinates",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "AddressId",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "Apartment",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "Entrance",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "Floor",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "EntryCode",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "CourierComment",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "LeaveAtDoor",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "Latitude",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.DropColumn(
            name: "Longitude",
            schema: "bff",
            table: "SavedAddresses");

        migrationBuilder.AddPrimaryKey(
            name: "PK_SavedAddresses",
            schema: "bff",
            table: "SavedAddresses",
            column: "CustomerId");
    }
}
