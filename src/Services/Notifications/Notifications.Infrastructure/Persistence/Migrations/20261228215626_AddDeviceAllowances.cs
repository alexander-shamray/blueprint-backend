using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>A count per customer of the installations they registered in the running window (ADR-426).</summary>
/// <remarks>Backward compatible with the version before (§7.4), which neither reads nor writes it.</remarks>
public partial class AddDeviceAllowances : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DeviceAllowances",
            schema: "notifications",
            columns: table => new
            {
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WindowStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Installations = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_DeviceAllowances", x => x.SubjectId));

        migrationBuilder.CreateIndex(
            name: "IX_DeviceAllowances_WindowStartedAt",
            schema: "notifications",
            table: "DeviceAllowances",
            column: "WindowStartedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DeviceAllowances", schema: "notifications");
    }
}
