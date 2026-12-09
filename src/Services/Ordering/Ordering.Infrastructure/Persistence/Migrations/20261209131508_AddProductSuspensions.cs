using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>§6.6's suspended mark, generated from <see cref="ProductSuspensionConfiguration"/> (ADR-291).</summary>
/// <remarks>A new table the previous release never reads, so it deploys ahead of the code that fills it (§7.4).</remarks>
public partial class AddProductSuspensions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductSuspensions",
            schema: "ordering",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IsSuspended = table.Column<bool>(type: "bit", nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductSuspensions", x => x.ProductId);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductSuspensions",
            schema: "ordering");
    }
}
