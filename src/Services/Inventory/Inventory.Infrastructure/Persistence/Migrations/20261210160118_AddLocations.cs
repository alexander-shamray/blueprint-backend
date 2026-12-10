using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

/// <summary>Adds <c>Locations</c> with the one enabled location today's stock pool stands for (ADR-317).</summary>
public partial class AddLocations : Migration
{
    // Fixed, so every deployment's first location has one id that the migrations moving stock onto it can name.
    private static readonly Guid FirstLocationId = Guid.Parse("0199b0c4-0000-7000-8000-000000000001");

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Locations",
            schema: "inventory",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Rank = table.Column<int>(type: "int", nullable: false),
                Enabled = table.Column<bool>(type: "bit", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Locations", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Locations_Code",
            schema: "inventory",
            table: "Locations",
            column: "Code",
            unique: true);

        migrationBuilder.InsertData(
            schema: "inventory",
            table: "Locations",
            columns: ["Id", "Code", "Name", "Rank", "Enabled"],
            values: new object[] { FirstLocationId, "MAIN", "Main", 0, true });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Locations",
            schema: "inventory");
    }
}
