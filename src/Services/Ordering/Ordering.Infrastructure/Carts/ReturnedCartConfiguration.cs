using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>One row a link and recipient.</summary>
/// <remarks>No foreign key to the link, which may be gone before its sender has settled what came back (ADR-355).
/// </remarks>
internal sealed class ReturnedCartConfiguration : IEntityTypeConfiguration<ReturnedCart>
{
    public void Configure(EntityTypeBuilder<ReturnedCart> builder)
    {
        builder.ToTable("ReturnedCarts", "ordering");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Shared).MapToken();
        builder.Property(c => c.Sender).HasConversion(id => id.Value, value => new CustomerId(value));
        builder.Property(c => c.Recipient).HasConversion(id => id.Value, value => new CustomerId(value));
        builder.Property(c => c.Currency).HasMaxLength(3);
        builder
            .Property(c => c.Differences)
            .HasConversion(
                differences => CartJson.Write(differences),
                json => CartJson.ReadDifferences(json),
                SharedCartMapping.Whole<CartDifference>())
            .HasColumnType("nvarchar(max)");

        builder
            .Property(c => c.Returned)
            .HasConversion(
                differences => CartJson.Write(differences!),
                json => CartJson.ReadDifferences(json),
                SharedCartMapping.Whole<CartDifference>())
            .HasColumnType("nvarchar(max)");

        // The sender settles under their own lock and the recipient returns under theirs, so a difference settled
        // out of what a second return has just replaced answers §10.5's 409.
        builder.Property(c => c.ReturnedAt).IsConcurrencyToken();

        builder.HasIndex(c => new { c.Shared, c.Recipient }).IsUnique();

        // What the sender's list and each side's erasure seek, and what AbandonedCartService does.
        builder.HasIndex(c => new { c.Sender, c.ReturnedAt });
        builder.HasIndex(c => c.Recipient);
        builder.HasIndex(c => c.ReturnedAt);
    }
}
