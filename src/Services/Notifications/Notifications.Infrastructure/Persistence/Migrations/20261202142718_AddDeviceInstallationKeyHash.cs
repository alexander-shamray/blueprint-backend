using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>Adds the hash of each installation's key, which alone may move its row (ADR-225).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): the column is nullable and that version names it nowhere, and a
/// row it writes holds none and takes the key of the next registration applied to it.
/// </remarks>
public partial class AddDeviceInstallationKeyHash : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "KeyHash",
            schema: "notifications",
            table: "DeviceInstallations",
            type: "binary(32)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "KeyHash",
            schema: "notifications",
            table: "DeviceInstallations");
    }
}
