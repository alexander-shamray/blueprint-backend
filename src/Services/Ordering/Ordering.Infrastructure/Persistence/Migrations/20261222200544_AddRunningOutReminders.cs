using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>When each customer is next reminded of what is running out, and of what they have been (ADR-364).</summary>
public partial class AddRunningOutReminders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RunningOutReminders",
            schema: "ordering",
            columns: table => new
            {
                CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastBoughtAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Reminded = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "N'[]'"),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_RunningOutReminders", x => x.CustomerId));

        migrationBuilder.CreateIndex(
            name: "IX_RunningOutReminders_DueAt",
            schema: "ordering",
            table: "RunningOutReminders",
            column: "DueAt",
            filter: "[DueAt] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_RunningOutReminders_LastBoughtAt",
            schema: "ordering",
            table: "RunningOutReminders",
            column: "LastBoughtAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RunningOutReminders",
            schema: "ordering");
    }
}
