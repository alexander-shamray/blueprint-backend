using Catalog.Domain.Products;
using Catalog.Infrastructure.ProductImages;
using Common.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>A product's gallery, with no <c>DbSet</c>, as its barcodes have none (§7.2).</summary>
internal sealed class GalleryImageConfiguration : IEntityTypeConfiguration<GalleryImage>
{
    public void Configure(EntityTypeBuilder<GalleryImage> builder)
    {
        builder.ToTable("ProductGalleryImages", "catalog");

        // Keyed by the object, not the place, so a reorder updates rows rather than swapping keys (ADR-300).
        builder.Property<ProductId>("ProductId");
        builder.HasKey("ProductId", nameof(GalleryImage.Key));

        // Compared as the aggregate compares a key, ordinally, for the barcode's reason.
        builder
            .Property(i => i.Key)
            .HasMaxLength(ProductImageKeys.LongestDestinationKeyLength)
            .UseCollation("Latin1_General_BIN2")
            .ValueGeneratedNever()
            .Metadata.SetValueComparer(new ValueComparer<string>(favorStructuralComparisons: false));
        builder
            .Property(i => i.Url)
            .HasMaxLength(ProductImageStoreOptions.MaxImageUrlLength);
    }
}
