using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// The category tree and a product's place in it (ADR-298), nullable for the release beside this one (§7.4); the
/// listing's indexes cover the unit and net content its price per kilogram or litre is read from, and the two
/// category indexes are created covered (ADR-179).
/// </summary>
public partial class AddCategories : Migration
{
    /// <summary>The public pair and the category pair, each including every column the listing reads.</summary>
    internal const string Covered =
        """
        CREATE INDEX IX_Products_PublishedAt_Id ON catalog.Products (PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status, Unit, NetContentAmount,
            NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_Name_Id ON catalog.Products (Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status, Unit, NetContentAmount,
            NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_CategoryId_PublishedAt_Id ON catalog.Products (CategoryId, PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status, Unit, NetContentAmount,
            NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_CategoryId_Name_Id ON catalog.Products (CategoryId, Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status, Unit, NetContentAmount,
            NetContentUnit)
        WITH (DROP_EXISTING = ON);
        """;

    /// <summary>The category pair on their keys alone, beside <c>CoverProductListingIndexes.Uncovered</c>.</summary>
    internal const string Uncovered =
        """
        CREATE INDEX IX_Products_CategoryId_PublishedAt_Id ON catalog.Products (CategoryId, PublishedAt, Id)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_CategoryId_Name_Id ON catalog.Products (CategoryId, Name, Id)
        WITH (DROP_EXISTING = ON);
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CategoryId",
            schema: "catalog",
            table: "Products",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Categories",
            schema: "catalog",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Depth = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Categories", x => x.Id);
                table.ForeignKey(
                    name: "FK_Categories_Categories_ParentId",
                    column: x => x.ParentId,
                    principalSchema: "catalog",
                    principalTable: "Categories",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId_Name_Id",
            schema: "catalog",
            table: "Products",
            columns: ["CategoryId", "Name", "Id"]);

        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId_PublishedAt_Id",
            schema: "catalog",
            table: "Products",
            columns: ["CategoryId", "PublishedAt", "Id"]);

        migrationBuilder.CreateIndex(
            name: "IX_Categories_ParentId_Name",
            schema: "catalog",
            table: "Categories",
            columns: ["ParentId", "Name"],
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_Products_Categories_CategoryId",
            schema: "catalog",
            table: "Products",
            column: "CategoryId",
            principalSchema: "catalog",
            principalTable: "Categories",
            principalColumn: "Id");

        migrationBuilder.Sql(Covered);
    }

    // The public pair goes back to its earlier cover first, since AddProductAttributes' rollback drops two columns
    // this one's cover includes.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(AddProductDraftsAndSuspensions.Covered);

        migrationBuilder.DropForeignKey(
            name: "FK_Products_Categories_CategoryId",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropTable(
            name: "Categories",
            schema: "catalog");

        migrationBuilder.DropIndex(
            name: "IX_Products_CategoryId_Name_Id",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_Products_CategoryId_PublishedAt_Id",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "CategoryId",
            schema: "catalog",
            table: "Products");
    }
}
