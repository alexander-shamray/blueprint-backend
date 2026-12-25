using Microsoft.EntityFrameworkCore.Migrations;

namespace Privacy.Infrastructure.Persistence.Migrations;

/// <summary>The index the repeat bound reads the requests closed lately through (ADR-389).</summary>
public partial class AddErasureRequestClosedIndex : Migration
{
    private static readonly string[] Included = ["SubjectKind", "SubjectHash"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder
            .CreateIndex(
                name: "IX_ErasureRequests_Closed",
                schema: "privacy",
                table: "ErasureRequests",
                column: "ClosedAt",
                filter: "[ClosedAt] IS NOT NULL")
            .Annotation("SqlServer:Include", Included);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ErasureRequests_Closed",
            schema: "privacy",
            table: "ErasureRequests");
    }
}
