using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>What <c>AmendmentMetricsProjection</c> has counted, so a redelivery counts nothing (§13.3).</summary>
internal sealed class OrderCountedFactConfiguration : IEntityTypeConfiguration<OrderCountedFact>
{
    public void Configure(EntityTypeBuilder<OrderCountedFact> builder)
    {
        builder.ToTable("OrderCountedFacts", "ordering");

        builder.HasKey(f => new { f.OrderId, f.Fact });
        builder
            .Property(f => f.Fact)
            .HasMaxLength(OrderCountedFact.MaxLength)
            .IsUnicode(false)
            .ValueGeneratedNever();
    }
}

/// <summary>One thing that happened to an order, by its kind and its own number or id.</summary>
internal sealed class OrderCountedFact
{
    public const int MaxLength = 64;

    public Guid OrderId { get; set; }
    public string Fact { get; set; } = null!;
}
