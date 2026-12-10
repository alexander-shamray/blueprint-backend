using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// The public pair and the category pair include <c>QuantityStep</c>, which the listing's row now reads beside its unit
/// (ADR-311), so each page stays covered (ADR-179).
/// </summary>
public partial class IncludeQuantityStepInListingIndexes : Migration
{
    /// <summary>The four listing indexes, each including every column the listing reads.</summary>
    internal const string Covered =
        """
        CREATE INDEX IX_Products_PublishedAt_Id ON catalog.Products (PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status, Unit, QuantityStep,
            NetContentAmount, NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_Name_Id ON catalog.Products (Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status, Unit, QuantityStep,
            NetContentAmount, NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_CategoryId_PublishedAt_Id ON catalog.Products (CategoryId, PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status, Unit, QuantityStep,
            NetContentAmount, NetContentUnit)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_CategoryId_Name_Id ON catalog.Products (CategoryId, Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status, Unit, QuantityStep,
            NetContentAmount, NetContentUnit)
        WITH (DROP_EXISTING = ON);
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Covered);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(AddCategories.Covered);
}
