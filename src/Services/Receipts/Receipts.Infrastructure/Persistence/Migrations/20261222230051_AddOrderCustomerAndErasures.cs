using Microsoft.EntityFrameworkCore.Migrations;

namespace Receipts.Infrastructure.Persistence.Migrations;

/// <summary>Whose order a record is, and §11.7's audit table (ADR-366).</summary>
/// <remarks>Compatible with the version before (§7.4), whose inserts take the null and the default.</remarks>
public partial class AddOrderCustomerAndErasures : Migration
{
    private static readonly string[] IncludedColumns = ["SubjectHash"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CustomerId",
            schema: "receipts",
            table: "Orders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ErasedUnder",
            schema: "receipts",
            table: "Orders",
            type: "nvarchar(max)",
            nullable: false,
            defaultValueSql: "N'[]'");

        migrationBuilder.CreateTable(
            name: "PersonalDataErasures",
            schema: "receipts",
            columns: table => new
            {
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectHash = table.Column<string>(
                    type: "char(64)",
                    unicode: false,
                    fixedLength: true,
                    maxLength: 64,
                    nullable: false),
                Count = table.Column<int>(type: "int", nullable: false),
                ErasedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PersonalDataErasures", x => x.RequestId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerId",
            schema: "receipts",
            table: "Orders",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_PersonalDataErasures_ClosedAt",
            schema: "receipts",
            table: "PersonalDataErasures",
            column: "ClosedAt")
            .Annotation("SqlServer:Include", IncludedColumns);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PersonalDataErasures",
            schema: "receipts");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CustomerId",
            schema: "receipts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "CustomerId",
            schema: "receipts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ErasedUnder",
            schema: "receipts",
            table: "Orders");
    }
}
