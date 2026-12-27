using Microsoft.EntityFrameworkCore.Migrations;

namespace Exchange.Infrastructure.Persistence.Migrations;

/// <summary>
/// When each flow was first tried, which the age of one never read to its end counts from.
/// </summary>
public partial class AddImportFlowFirstTriedAt : Migration
{
    // A flow no replica tries again would otherwise have no age at all.
    private const string BackfillSql =
        """
        UPDATE exchange.ImportFlows
        SET FirstTriedAt = COALESCE(FullStartedAt, FailingSince)
        WHERE LastReadAt IS NULL;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "FirstTriedAt",
            schema: "exchange",
            table: "ImportFlows",
            type: "datetimeoffset(7)",
            nullable: true);

        // EXEC, since an idempotent script compiles the batch before the column above exists.
        migrationBuilder.Sql($"EXEC(N'{BackfillSql}');");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "FirstTriedAt", schema: "exchange", table: "ImportFlows");
}
