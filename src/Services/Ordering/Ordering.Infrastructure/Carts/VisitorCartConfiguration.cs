using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Carts;

namespace Ordering.Infrastructure.Carts;

/// <summary>One row a visitor's token, under its hash alone (ADR-350).</summary>
internal sealed class VisitorCartConfiguration : IEntityTypeConfiguration<VisitorCart>
{
    public void Configure(EntityTypeBuilder<VisitorCart> builder)
    {
        builder.ToTable("VisitorCarts", "ordering");

        builder.HasKey(c => c.Key);
        builder
            .Property(c => c.Key)
            .HasConversion(
                key => Convert.FromHexString(key.Hash),
                hash => new VisitorCartKey(Convert.ToHexString(hash)))
            .HasColumnName("TokenHash")
            .HasMaxLength(SHA256.HashSizeInBytes)
            .IsFixedLength()
            .ValueGeneratedNever();

        builder.MapState();
    }
}
