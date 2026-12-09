using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A product's status, defaulted for every row older than it and for the release still running beside this one,
/// whose insert does not name it (§7.4, ADR-292); and the public listing's two indexes, covering it again.
/// </summary>
/// <remarks>DROP_EXISTING rebuilds each index in place, as CoverProductListingIndexes does (ADR-179).</remarks>
public partial class AddProductStatus : Migration
{
    /// <summary>CoverProductListingIndexes' three, the public listing's two with the status included.</summary>
    internal const string Covered =
        """
        CREATE INDEX IX_Products_PublishedAt_Id ON catalog.Products (PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_Name_Id ON catalog.Products (Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_SellerId_PublishedAt_Id ON catalog.Products (SellerId, PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt)
        WITH (DROP_EXISTING = ON);
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Status",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "Published");

        migrationBuilder.Sql(Covered);
    }

    // The indexes first, since one that includes the column refuses its drop.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(CoverProductListingIndexes.Covered);

        migrationBuilder.DropColumn(
            name: "Status",
            schema: "catalog",
            table: "Products");
    }
}
