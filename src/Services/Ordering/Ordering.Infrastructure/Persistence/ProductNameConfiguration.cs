using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>The half of §6.6's <c>ordering.Products</c> the packing reads need: the name and its watermark
/// (ADR-333).</summary>
internal sealed class ProductNameConfiguration : IEntityTypeConfiguration<ProductName>
{
    public void Configure(EntityTypeBuilder<ProductName> builder)
    {
        builder.ToTable("Products", "ordering");

        builder.HasKey(p => p.ProductId);

        builder.Property(p => p.Name).HasMaxLength(ProductName.MaxLength);

        // The packer's search pages in this order, so a page stops at its last row rather than sorting every match.
        builder
            .HasIndex(p => new { p.Name, p.ProductId })
            .HasDatabaseName("IX_Products_Name");
    }
}

/// <summary>A product's own name and the stamp of the newest event that carried one (ADR-333).</summary>
internal sealed class ProductName
{
    /// <summary>Catalog's product-name column width, copied because §4.2 lets Ordering reach no Catalog type.</summary>
    public const int MaxLength = 200;

    public Guid ProductId { get; set; }
    public string Name { get; set; } = null!;
    public DateTimeOffset NamedAt { get; set; }
}
