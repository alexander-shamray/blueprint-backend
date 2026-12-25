using Microsoft.EntityFrameworkCore.Migrations;

namespace Notifications.Infrastructure.Persistence.Migrations;

/// <summary>A key per erased subject, and which audit rows have one, so a check hashes only the rest
/// (ADR-390).</summary>
/// <remarks>Backward compatible with the version before (§7.4): a row it writes takes the default, and is tried by
/// its hash.</remarks>
public partial class AddErasedSubjectKeys : Migration
{
    private static readonly string[] IncludedColumns = ["SubjectHash"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SubjectKeyed",
            schema: "notifications",
            table: "PersonalDataErasures",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "ErasedSubjectKeys",
            schema: "notifications",
            columns: table => new
            {
                SubjectKey = table.Column<string>(
                    type: "char(64)",
                    unicode: false,
                    fixedLength: true,
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ErasedSubjectKeys", x => x.SubjectKey));

        migrationBuilder.CreateIndex(
            name: "IX_PersonalDataErasures_Unkeyed",
            schema: "notifications",
            table: "PersonalDataErasures",
            column: "ClosedAt",
            filter: "[SubjectKeyed] = 0")
            .Annotation("SqlServer:Include", IncludedColumns);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ErasedSubjectKeys", schema: "notifications");

        migrationBuilder.DropIndex(
            name: "IX_PersonalDataErasures_Unkeyed",
            schema: "notifications",
            table: "PersonalDataErasures");

        migrationBuilder.DropColumn(
            name: "SubjectKeyed",
            schema: "notifications",
            table: "PersonalDataErasures");
    }
}
