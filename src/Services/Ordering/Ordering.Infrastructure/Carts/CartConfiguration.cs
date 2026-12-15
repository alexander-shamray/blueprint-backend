using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>One row a customer (ADR-349).</summary>
internal sealed class CartConfiguration : IEntityTypeConfiguration<Cart>
{
    public void Configure(EntityTypeBuilder<Cart> builder)
    {
        builder.ToTable("Carts", "ordering");

        builder.HasKey(c => c.CustomerId);
        builder
            .Property(c => c.CustomerId)
            .HasConversion(id => id.Value, value => new CustomerId(value))
            .ValueGeneratedNever();

        builder.Property(c => c.CopyOf).MapToken();

        builder.MapState();
    }
}
