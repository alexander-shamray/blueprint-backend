using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;

namespace Ordering.Infrastructure.Carts;

/// <summary>The columns both kinds of cart have, whatever keys the row (ADR-350).</summary>
/// <remarks>The lists are in JSON columns, since each is read whole with its cart (ADR-349).</remarks>
internal static class CartStateMapping
{
    internal static void MapState<TCart>(this EntityTypeBuilder<TCart> builder)
        where TCart : CartState
    {
        builder.Property(c => c.Currency).HasMaxLength(3);

        // A row the expiry deleted under a change answers §10.5's 409 rather than a lost write.
        builder.Property(c => c.Version).IsConcurrencyToken();

        builder.Property(c => c.Lines).MapLines();
        builder
            .Property(c => c.Codes)
            .HasConversion(
                codes => CartJson.Write(codes),
                json => CartJson.ReadCodes(json),
                SharedCartMapping.Whole<string>())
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
