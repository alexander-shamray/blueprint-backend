using Catalog.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>A product's barcodes, with no <c>DbSet</c>: one is reached only through its product (§7.2).</summary>
internal sealed class ProductBarcodeConfiguration : IEntityTypeConfiguration<ProductBarcode>
{
    public void Configure(EntityTypeBuilder<ProductBarcode> builder)
    {
        builder.ToTable("ProductBarcodes", "catalog");

        builder.Property<ProductId>("ProductId");
        builder.HasKey("ProductId", nameof(ProductBarcode.Value));

        // ExternalId's collation, for its reason.
        builder
            .Property(b => b.Value)
            .HasColumnName("Barcode")
            .HasMaxLength(ProductBarcode.MaxLength)
            .UseCollation("Latin1_General_BIN2")
            .ValueGeneratedNever()
            // The provider compares a string key without case, which the collation does not.
            .Metadata.SetValueComparer(new ValueComparer<string>(favorStructuralComparisons: false));

        builder
            .Property(b => b.TakenFor)
            .HasColumnName("SellerId")
            .HasConversion(id => id!.Value.Value, value => new SellerId(value));

        // ADR-283's rule: a withdrawal clears the seller, and the filter then leaves the row out.
        builder
            .HasIndex(b => new { b.TakenFor, b.Value })
            .IsUnique()
            .HasFilter("[SellerId] IS NOT NULL");
    }
}
