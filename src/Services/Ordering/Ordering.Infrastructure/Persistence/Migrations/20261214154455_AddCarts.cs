using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A row a customer who has put something in a cart, and the index its expiry seeks by (ADR-349).</summary>
public partial class AddCarts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Carts",
            schema: "ordering",
            columns: table => new
            {
                CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Version = table.Column<long>(type: "bigint", nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Codes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                DestinationPostalCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                DestinationCity = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                DestinationCountry = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_Carts", x => x.CustomerId));

        migrationBuilder.CreateIndex(
            name: "IX_Carts_ChangedAt",
            schema: "ordering",
            table: "Carts",
            column: "ChangedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(
            name: "Carts",
            schema: "ordering");
}
