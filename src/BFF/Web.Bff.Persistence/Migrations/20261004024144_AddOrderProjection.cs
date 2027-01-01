using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Web.Bff.Persistence.Migrations;

/// <summary>
/// ADR-051's tables and §9.5's inbox, generated from the configurations: they are the source of truth, and the
/// <c>.Designer.cs</c> and snapshot beside it are machine-owned.
/// </summary>
public partial class AddOrderProjection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "bff");

        migrationBuilder.CreateTable(
            name: "InboxMessages",
            schema: "bff",
            columns: table => new
            {
                MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Endpoint = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false, collation: "Latin1_General_BIN2"),
                HandledAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InboxMessages", x => new { x.MessageId, x.Endpoint });
            });

        migrationBuilder.CreateIndex(
            name: "IX_Inbox_HandledAt",
            schema: "bff",
            table: "InboxMessages",
            column: "HandledAt");

        CreateOrders(migrationBuilder);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "InboxMessages",
            schema: "bff");

        DropOrders(migrationBuilder);
    }

    // The order tables' half goes with Ordering and the inbox stays, so each is in a file of its own (ADR-456).
    static partial void CreateOrders(MigrationBuilder migrationBuilder);

    static partial void DropOrders(MigrationBuilder migrationBuilder);
}
