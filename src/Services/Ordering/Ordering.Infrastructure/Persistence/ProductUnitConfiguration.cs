using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Common;

namespace Ordering.Infrastructure.Persistence;

/// <summary>The unit, step, tolerance and tax category a product was published with (§6.6).</summary>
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

        // Null for a product with no category, and for a row older than the column until Catalog's republish.
        builder.Property(u => u.TaxCategory).HasMaxLength(TaxRate.CategoryMaxLength);
    }
}

/// <summary>A row of the table: fixed at publication, so any copy of the event writes the same one (ADR-268).</summary>
internal sealed class ProductUnit
{
    public Guid ProductId { get; set; }
    public string Unit { get; set; } = null!;
    public decimal QuantityStep { get; set; }
    public decimal QuantityTolerance { get; set; }
    public string? TaxCategory { get; set; }
}
