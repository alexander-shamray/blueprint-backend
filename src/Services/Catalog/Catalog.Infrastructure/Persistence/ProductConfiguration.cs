using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Categories;
using Catalog.Domain.Products;
using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>§7.2's pattern: configuration in a class, never in attributes on the domain type.</summary>
internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    internal const string PublishedHasPrice = "CK_Products_PublishedHasPrice";

    /// <summary>A draft may have no price yet, and a published product always has one (ADR-293).</summary>
    internal const string PublishedHasPriceSql =
        "[Status] <> N'Published' OR ([PriceAmount] IS NOT NULL AND [PriceCurrency] IS NOT NULL)";

    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable(
            "Products",
            "catalog",
            table => table.HasCheckConstraint(PublishedHasPrice, PublishedHasPriceSql));
        builder.HasKey(p => p.Id);

        builder
            .Property(p => p.Id)
            .HasConversion(id => id.Value, value => new ProductId(value))
            .ValueGeneratedNever();

        builder
            .Property(p => p.Name)
            .HasMaxLength(PublishProductValidator.MaxNameLength);
        builder
            .Property(p => p.Description)
            .HasMaxLength(Product.MaxDescriptionLength);

        // ThumbnailUrl takes the 400 default from §7.2's string convention.

        // A complex type: columns on the same table and no identity, as a value object has none (§7.2). Optional,
        // so a draft with no price is null in both columns.
        builder.ComplexProperty(
            p => p.Price,
            price =>
            {
                price.Property(m => m.Amount).HasColumnName("PriceAmount").HasPrecision(19, 4);
                price.Property(m => m.Currency).HasColumnName("PriceCurrency").HasMaxLength(3);
            });

        // Nullable both ways: a row with no seller is one no caller owns (ADR-074).
        builder
            .Property(p => p.Seller)
            .HasColumnName("SellerId")
            .HasConversion(id => id!.Value.Value, value => new SellerId(value));

        // A default for the release still running beside this one, whose insert does not name the column (§7.4);
        // Product.Publish always sets it, so this release never relies on it (ADR-075).
        builder
            .Property(p => p.LastEventAt)
            .HasDefaultValueSql("SYSDATETIMEOFFSET()");

        // Defaults on LastEventAt's terms (§7.4), and the piece every row older than the columns is (ADR-268). Each
        // precision is stated, because the decimal convention is money's.
        builder
            .Property(p => p.Unit)
            .HasMaxLength(3)
            .HasDefaultValue(UnitsOfMeasure.Piece);
        builder
            .Property(p => p.QuantityStep)
            .HasPrecision(19, UnitsOfMeasure.MaxDecimalPlaces)
            .HasDefaultValue(Product.DefaultQuantityStep);
        builder
            .Property(p => p.QuantityTolerance)
            .HasPrecision(5, Product.ToleranceDecimalPlaces)
            .HasDefaultValue(Product.DefaultQuantityTolerance);

        // Nullable, so the release beside this one inserts without naming it (§7.4); null is the table's default.
        builder
            .Property(p => p.TaxCategory)
            .HasMaxLength(OpenCode.MaxLength);

        // A binary collation, so the unique index and the aggregate's ordinal comparison agree on what is equal.
        builder
            .Property(p => p.ExternalId)
            .HasMaxLength(Product.MaxExternalIdLength)
            .UseCollation("Latin1_General_BIN2");
        builder
            .Property(p => p.AccountingName)
            .HasMaxLength(PublishProductValidator.MaxNameLength);

        // A default on LastEventAt's terms (§7.4).
        builder
            .Property(p => p.MinimumRemainingShelfLifeDays)
            .HasDefaultValue(0);

        // ADR-295's attributes, each nullable, so the release beside this one inserts without naming them (§7.4).
        builder
            .Property(p => p.Brand)
            .HasMaxLength(Product.MaxBrandLength);
        builder
            .Property(p => p.Composition)
            .HasMaxLength(Product.MaxCompositionLength);
        builder.ComplexProperty(
            p => p.NetContent,
            content =>
            {
                content
                    .Property(c => c.Amount)
                    .HasColumnName("NetContentAmount")
                    .HasPrecision(9, NetContent.DecimalPlaces);
                content.Property(c => c.Unit).HasColumnName("NetContentUnit").HasMaxLength(3);
            });

        // Nullable, as the attributes are, for the release beside this one (§7.4); no cascade, since a category is
        // never removed (ADR-298).
        builder
            .Property(p => p.Category)
            .HasColumnName("CategoryId")
            .HasConversion(id => id!.Value.Value, value => new CategoryId(value));
        builder
            .HasOne<Category>()
            .WithMany()
            .HasForeignKey(p => p.Category)
            .OnDelete(DeleteBehavior.NoAction);

        // By name, as every status column is, with a default on LastEventAt's terms (§7.4): every row older than
        // the column, and every insert of the release beside this one, is a published product (ADR-292). The
        // sentinel is the zero no member has, so the aggregate's status is always written.
        builder
            .Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(16)
            .HasDefaultValue(ProductStatus.Published)
            .HasSentinel(default(ProductStatus));

        // Defaults on LastEventAt's terms (§7.4): every row older than the columns is on sale (ADR-291).
        builder
            .Property(p => p.SuspendedBySource)
            .HasDefaultValue(false);
        builder
            .Property(p => p.SuspendedByOperator)
            .HasDefaultValue(false);

        // Optimistic concurrency — SQL Server maintains this automatically.
        builder.Property(p => p.Version).IsRowVersion();

        // The exact seek §6.5's keyset predicate performs, once per ordering ADR-073 admits, in the catalogue and in
        // a category (ADR-298), and once for a seller's own list (ADR-074). Each includes every column its read
        // takes, written by hand, IncludeQuantityStepInListingIndexes' four and the seller's in
        // AddProductDraftsAndSuspensions: IncludeProperties cannot name the price's columns (ADR-179).
        builder.HasIndex(p => new { p.PublishedAt, p.Id });
        builder.HasIndex(p => new { p.Name, p.Id });
        builder.HasIndex(p => new { p.Category, p.PublishedAt, p.Id });
        builder.HasIndex(p => new { p.Category, p.Name, p.Id });
        builder.HasIndex(p => new { p.Seller, p.PublishedAt, p.Id });

        // The seek of the search index's delta, which reads the rows whose version moved since its last read (ADR-306).
        builder.HasIndex(p => p.Version);

        // ADR-283's rule, and the seek that finds a product by its external identifier.
        builder
            .HasIndex(p => new { p.Seller, p.ExternalId })
            .IsUnique()
            .HasFilter("[ExternalId] IS NOT NULL");

        // A related entity, as §7.2 has an aggregate's children; the repository includes it.
        builder
            .HasMany(p => p.Barcodes)
            .WithOne()
            .HasForeignKey("ProductId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Navigation(p => p.Barcodes)
            .HasField("_barcodes")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder
            .HasMany(p => p.Localisations)
            .WithOne()
            .HasForeignKey("ProductId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Navigation(p => p.Localisations)
            .HasField("_localisations")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder
            .HasMany(p => p.Gallery)
            .WithOne()
            .HasForeignKey("ProductId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Navigation(p => p.Gallery)
            .HasField("_gallery")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(p => p.DomainEvents);
    }
}
