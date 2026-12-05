using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>An intent's reference compared as the provider wrote it, case included (ADR-244).</summary>
/// <remarks>
/// ADR-244: the release before it reads and writes the column unchanged; only its lookup stops matching a reference
/// spelled another way. The filtered index on the column is dropped and created again around the change.
/// </remarks>
public partial class BinaryIntentReference : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Reference",
            schema: "payments",
            table: "PaymentIntents",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true,
            collation: "Latin1_General_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(100)",
            oldMaxLength: 100,
            oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Reference",
            schema: "payments",
            table: "PaymentIntents",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(100)",
            oldMaxLength: 100,
            oldNullable: true,
            oldCollation: "Latin1_General_BIN2");
    }
}
