using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>Each product's barcodes as Catalog last stated them, which the packer's search matches (ADR-360).</summary>
internal sealed class ProductBarcodeConfiguration : IEntityTypeConfiguration<ProductBarcode>
{
    public void Configure(EntityTypeBuilder<ProductBarcode> builder)
    {
        builder.ToTable("ProductBarcodes", "ordering");

        builder.HasKey(b => new { b.ProductId, b.Barcode });

        // Catalog's own column's collation, or two codes it tells apart would be one key here.
        builder
            .Property(b => b.Barcode)
            .HasMaxLength(ProductBarcode.MaxLength)
            .UseCollation("Latin1_General_BIN2")
            .ValueGeneratedNever()
            .Metadata.SetValueComparer(new ValueComparer<string>(favorStructuralComparisons: false));
    }
}

/// <summary>When a product's barcodes were last stated, which no row of an empty set could say (ADR-360).</summary>
internal sealed class ProductBarcodeStampConfiguration : IEntityTypeConfiguration<ProductBarcodeStamp>
{
    public void Configure(EntityTypeBuilder<ProductBarcodeStamp> builder)
    {
        builder.ToTable("ProductBarcodeStamps", "ordering");

        builder.HasKey(s => s.ProductId);
        builder.Property(s => s.ProductId).ValueGeneratedNever();
    }
}

/// <summary>One barcode of a product; two products may carry the same one, as two sellers' may (ADR-283).</summary>
internal sealed class ProductBarcode
{
    /// <summary>Catalog's barcode width, copied because §4.2 lets Ordering reach no Catalog type.</summary>
    public const int MaxLength = 64;

    public Guid ProductId { get; set; }
    public string Barcode { get; set; } = null!;
}

/// <summary>The stamp of the newest event that stated a product's barcodes.</summary>
internal sealed class ProductBarcodeStamp
{
    public Guid ProductId { get; set; }
    public DateTimeOffset StatedAt { get; set; }
}
