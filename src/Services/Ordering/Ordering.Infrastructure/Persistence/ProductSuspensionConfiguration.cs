using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>Whether Catalog last said a product is suspended, at product level, for §6.6's price projection.</summary>
/// <remarks>
/// Its own table, not a price column: neither event carries a currency, and only they move it, never a price
/// (ADR-291).
/// </remarks>
internal sealed class ProductSuspensionConfiguration : IEntityTypeConfiguration<ProductSuspension>
{
    public void Configure(EntityTypeBuilder<ProductSuspension> builder)
    {
        builder.ToTable("ProductSuspensions", "ordering");

        builder.HasKey(s => s.ProductId);
    }
}

/// <summary>A row of the table: the newest <c>ProductSuspended</c> or <c>ProductResumed</c> seen, and which.</summary>
internal sealed class ProductSuspension
{
    public Guid ProductId { get; set; }
    public bool IsSuspended { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}
