using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A row a visitor who has put something in a cart, and the index its expiry seeks by (ADR-350).</summary>
public partial class AddVisitorCarts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "VisitorCarts",
            schema: "ordering",
            columns: table => new
            {
                TokenHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Version = table.Column<long>(type: "bigint", nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Codes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                DestinationPostalCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                DestinationCity = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                DestinationCountry = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_VisitorCarts", x => x.TokenHash));

        migrationBuilder.CreateIndex(
            name: "IX_VisitorCarts_ChangedAt",
            schema: "ordering",
            table: "VisitorCarts",
            column: "ChangedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(
            name: "VisitorCarts",
            schema: "ordering");
}
