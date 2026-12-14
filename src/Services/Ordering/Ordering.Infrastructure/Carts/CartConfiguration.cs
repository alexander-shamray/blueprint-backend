using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>One row a customer, its lists in JSON columns: each is read whole with its cart (ADR-349).</summary>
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

        builder.Property(c => c.Currency).HasMaxLength(3);

        // A row the expiry deleted under a change answers §10.5's 409 rather than a lost write.
        builder.Property(c => c.Version).IsConcurrencyToken();

        builder
            .Property(c => c.Lines)
            .HasConversion(
                lines => CartJson.Write(lines),
                json => CartJson.ReadLines(json),
                new ValueComparer<IReadOnlyList<CartLine>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, line) => HashCode.Combine(h, line)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)");
        builder
            .Property(c => c.Codes)
            .HasConversion(
                codes => CartJson.Write(codes),
                json => CartJson.ReadCodes(json),
                new ValueComparer<IReadOnlyList<string>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, code) => HashCode.Combine(h, code)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)");

        builder.OwnsOne(
            c => c.Destination,
            destination =>
            {
                destination.Property(d => d.PostalCode).HasColumnName("DestinationPostalCode").HasMaxLength(20);
                destination.Property(d => d.City).HasColumnName("DestinationCity").HasMaxLength(100);
                destination.Property(d => d.Country).HasColumnName("DestinationCountry").HasMaxLength(2);
            });

        // What AbandonedCartService seeks.
        builder.HasIndex(c => c.ChangedAt);
    }
}
