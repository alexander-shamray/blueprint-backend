using Microsoft.EntityFrameworkCore.Migrations;

namespace Catalog.Infrastructure.Persistence.Migrations;

/// <summary>
/// A draft's optional price and the check that a published product has one (ADR-293), and the two suspensions
/// with the stamp ADR-090's republish restages (ADR-291), each defaulted for the release beside this one (§7.4).
/// </summary>
/// <remarks>
/// The three listing indexes include the price, which refuses its change of nullability, so they are uncovered
/// around it and covered again, the seller's now with the status and the flags its read takes (ADR-179).
/// </remarks>
public partial class AddProductDraftsAndSuspensions : Migration
{
    /// <summary>AddProductStatus's public pair, and the seller's with what its read now takes.</summary>
    internal const string Covered =
        """
        CREATE INDEX IX_Products_PublishedAt_Id ON catalog.Products (PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_Name_Id ON catalog.Products (Name, Id)
        INCLUDE (ThumbnailUrl, PriceAmount, PriceCurrency, PublishedAt, WithdrawnAt, Status)
        WITH (DROP_EXISTING = ON);

        CREATE INDEX IX_Products_SellerId_PublishedAt_Id ON catalog.Products (SellerId, PublishedAt, Id)
        INCLUDE (Name, ThumbnailUrl, PriceAmount, PriceCurrency, WithdrawnAt, Status, SuspendedBySource,
            SuspendedByOperator)
        WITH (DROP_EXISTING = ON);
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(CoverProductListingIndexes.Uncovered);

        migrationBuilder.AlterColumn<string>(
            name: "PriceCurrency",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(3)",
            oldMaxLength: 3);

        migrationBuilder.AlterColumn<decimal>(
            name: "PriceAmount",
            schema: "catalog",
            table: "Products",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,4)",
            oldPrecision: 19,
            oldScale: 4);

        migrationBuilder.AddColumn<bool>(
            name: "SuspendedByOperator",
            schema: "catalog",
            table: "Products",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "SuspendedBySource",
            schema: "catalog",
            table: "Products",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SuspensionChangedAt",
            schema: "catalog",
            table: "Products",
            type: "datetimeoffset(7)",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Products_PublishedHasPrice",
            schema: "catalog",
            table: "Products",
            sql: "[Status] <> N'Published' OR ([PriceAmount] IS NOT NULL AND [PriceCurrency] IS NOT NULL)");

        migrationBuilder.Sql(Covered);
    }

    // A draft with no price fails the columns' return to NOT NULL, and so the rollback, rather than being deleted.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(CoverProductListingIndexes.Uncovered);

        migrationBuilder.DropCheckConstraint(
            name: "CK_Products_PublishedHasPrice",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "SuspendedByOperator",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "SuspendedBySource",
            schema: "catalog",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "SuspensionChangedAt",
            schema: "catalog",
            table: "Products");

        migrationBuilder.AlterColumn<string>(
            name: "PriceCurrency",
            schema: "catalog",
            table: "Products",
            type: "nvarchar(3)",
            maxLength: 3,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(3)",
            oldMaxLength: 3,
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "PriceAmount",
            schema: "catalog",
            table: "Products",
            type: "decimal(19,4)",
            precision: 19,
            scale: 4,
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(19,4)",
            oldPrecision: 19,
            oldScale: 4,
            oldNullable: true);

        migrationBuilder.Sql(AddProductStatus.Covered);
    }
}
