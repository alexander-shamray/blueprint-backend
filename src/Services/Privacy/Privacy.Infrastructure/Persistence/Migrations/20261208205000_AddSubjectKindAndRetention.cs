using Microsoft.EntityFrameworkCore.Migrations;

namespace Privacy.Infrastructure.Persistence.Migrations;

/// <summary>A request's kind of subject, one open per kind, and how long a holder may keep a record (ADR-276).</summary>
public partial class AddSubjectKindAndRetention : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "UX_ErasureRequests_Subject",
            schema: "privacy",
            table: "ErasureRequests");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "MayRetainUntil",
            schema: "privacy",
            table: "ErasureRequests",
            type: "datetimeoffset(7)",
            nullable: true);

        // Every request so far was about a customer, and so is one a replica of the release before still inserts
        // without the column (§7.4).
        migrationBuilder.AddColumn<string>(
            name: "SubjectKind",
            schema: "privacy",
            table: "ErasureRequests",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "Customer");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "RetainedUntil",
            schema: "privacy",
            table: "ErasureCompletions",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "UX_ErasureRequests_Subject",
            schema: "privacy",
            table: "ErasureRequests",
            columns: ["SubjectId", "SubjectKind"],
            unique: true,
            filter: "[SubjectId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "UX_ErasureRequests_Subject",
            schema: "privacy",
            table: "ErasureRequests");

        migrationBuilder.DropColumn(
            name: "MayRetainUntil",
            schema: "privacy",
            table: "ErasureRequests");

        migrationBuilder.DropColumn(
            name: "SubjectKind",
            schema: "privacy",
            table: "ErasureRequests");

        migrationBuilder.DropColumn(
            name: "RetainedUntil",
            schema: "privacy",
            table: "ErasureCompletions");

        migrationBuilder.CreateIndex(
            name: "UX_ErasureRequests_Subject",
            schema: "privacy",
            table: "ErasureRequests",
            column: "SubjectId",
            unique: true,
            filter: "[SubjectId] IS NOT NULL");
    }
}
