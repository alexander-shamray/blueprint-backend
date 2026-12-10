using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>The unit, step and tolerance a product was published with, for §6.6's price projection.</summary>
/// <remarks>
/// Its own table, not price columns: a product has one of each in every currency, and only <c>ProductPublished</c>
/// carries them (ADR-311).
/// </remarks>
internal sealed class ProductUnitConfiguration : IEntityTypeConfiguration<ProductUnit>
{
    public void Configure(EntityTypeBuilder<ProductUnit> builder)
    {
        builder.ToTable("ProductUnits", "ordering");

        builder.HasKey(u => u.ProductId);

        builder.Property(u => u.Unit).HasMaxLength(3);

        // The step is a quantity, so it takes a quantity's column; the tolerance Catalog's ToleranceDecimalPlaces.
        builder.Property(u => u.QuantityStep).HasQuantityPrecision();
        builder.Property(u => u.QuantityTolerance).HasPrecision(5, 4);
    }
}

/// <summary>A row of the table: fixed at publication, so any copy of the event writes the same one (ADR-268).</summary>
internal sealed class ProductUnit
{
    public Guid ProductId { get; set; }
    public string Unit { get; set; } = null!;
    public decimal QuantityStep { get; set; }
    public decimal QuantityTolerance { get; set; }
}
