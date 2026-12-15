using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>One row a link (ADR-355).</summary>
internal sealed class SharedCartConfiguration : IEntityTypeConfiguration<SharedCart>
{
    public void Configure(EntityTypeBuilder<SharedCart> builder)
    {
        builder.ToTable("SharedCarts", "ordering");

        builder.HasKey(c => c.Key);
        builder.Property(c => c.Key).MapToken().ValueGeneratedNever();
        builder.Property(c => c.Sender).HasConversion(id => id.Value, value => new CustomerId(value));
        builder.Property(c => c.Currency).HasMaxLength(3);
        builder.Property(c => c.Lines).MapLines();

        // What the sender's links and their erasure seek, and what AbandonedCartService does.
        builder.HasIndex(c => c.Sender);
        builder.HasIndex(c => c.ExpiresAt);
    }
}
