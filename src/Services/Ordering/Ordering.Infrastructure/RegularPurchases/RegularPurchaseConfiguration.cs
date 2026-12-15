using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.RegularPurchases;

/// <summary>A product of one customer's profile (ADR-353).</summary>
/// <remarks>Mapped by EF for the migration, and read and written by Dapper (§6.6).</remarks>
internal sealed class RegularPurchaseRow
{
    public Guid CustomerId { get; set; }
    public Guid ProductId { get; set; }
    public int PurchaseDays { get; set; }
    public DateTimeOffset FirstBoughtAt { get; set; }
    public DateTimeOffset LastBoughtAt { get; set; }
    public decimal LastQuantity { get; set; }
    public DateTimeOffset RunsOutAt { get; set; }
}

internal sealed class RegularPurchaseConfiguration : IEntityTypeConfiguration<RegularPurchaseRow>
{
    public void Configure(EntityTypeBuilder<RegularPurchaseRow> builder)
    {
        builder.ToTable("RegularPurchases", "ordering");
        builder.HasKey(p => new { p.CustomerId, p.ProductId });
        builder.Property(p => p.LastQuantity).HasQuantityPrecision();

        // What ForgottenPurchaseService seeks.
        builder.HasIndex(p => p.LastBoughtAt);
    }
}

/// <summary>A customer who switched the profile off; one with no row has it (ADR-353).</summary>
internal sealed class RegularPurchaseOptOut
{
    public Guid CustomerId { get; set; }
    public DateTimeOffset SwitchedOffAt { get; set; }

    /// <summary>The erasure requests the customer was under when they chose, whose reissue keeps the choice.</summary>
    public string ErasedUnder { get; set; } = null!;
}

internal sealed class RegularPurchaseOptOutConfiguration : IEntityTypeConfiguration<RegularPurchaseOptOut>
{
    public void Configure(EntityTypeBuilder<RegularPurchaseOptOut> builder)
    {
        builder.ToTable("RegularPurchaseOptOuts", "ordering");
        builder.HasKey(o => o.CustomerId);
        builder.Property(o => o.CustomerId).ValueGeneratedNever();

        // A JSON column, on Orders.ErasedUnder's argument (ADR-099). The model's MaxLength is cleared too, or the
        // migration would carry the convention's beside nvarchar(max).
        builder
            .Property(o => o.ErasedUnder)
            .HasColumnType("nvarchar(max)")
            .Metadata
            .SetMaxLength(null);
    }
}
