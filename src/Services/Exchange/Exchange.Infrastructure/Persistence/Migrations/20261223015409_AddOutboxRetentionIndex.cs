using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Exchange.Infrastructure.Persistence.Migrations;

/// <summary>
/// The index §9.4's retention purge deletes through, generated from <see cref="OutboxMessageConfiguration"/>,
/// because <c>IX_Outbox_Unprocessed</c> excludes every row the purge targets.
/// </summary>
public partial class AddOutboxRetentionIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Outbox_Processed",
            schema: "exchange",
            table: "OutboxMessages",
            column: "ProcessedAt",
            filter: "[ProcessedAt] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Outbox_Processed",
            schema: "exchange",
            table: "OutboxMessages");
    }
}
