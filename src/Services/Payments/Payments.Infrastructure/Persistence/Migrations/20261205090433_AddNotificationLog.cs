using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The log of what each channel reported, and the index a report finds its intent by (ADR-241).</summary>
/// <remarks>ADR-241: additive, so the release before it runs unchanged beside it.</remarks>
public partial class AddNotificationLog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PaymentNotifications",
            schema: "payments",
            columns: table => new
            {
                Channel = table.Column<string>(
                    type: "varchar(64)",
                    unicode: false,
                    maxLength: 64,
                    nullable: false,
                    collation: "Latin1_General_BIN2"),
                EventId = table.Column<string>(
                    type: "nvarchar(100)",
                    maxLength: 100,
                    nullable: false,
                    collation: "Latin1_General_BIN2"),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Kind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                Currency = table.Column<string>(
                    type: "char(3)",
                    unicode: false,
                    fixedLength: true,
                    maxLength: 3,
                    nullable: false),
                OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Outcome = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_PaymentNotifications", x => new { x.Channel, x.EventId }));

        migrationBuilder.CreateIndex(
            name: "IX_PaymentIntents_Channel_Reference",
            schema: "payments",
            table: "PaymentIntents",
            columns: ["Channel", "Reference"],
            filter: "[Reference] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_PaymentNotifications_ReceivedAt",
            schema: "payments",
            table: "PaymentNotifications",
            column: "ReceivedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PaymentNotifications", schema: "payments");

        migrationBuilder.DropIndex(
            name: "IX_PaymentIntents_Channel_Reference",
            schema: "payments",
            table: "PaymentIntents");
    }
}
