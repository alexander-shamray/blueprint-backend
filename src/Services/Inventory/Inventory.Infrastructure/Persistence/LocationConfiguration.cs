using Inventory.Domain.Locations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence;

/// <summary>§7.2's pattern: configuration in a class, never in attributes on the domain type.</summary>
internal sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.ToTable("Locations", "inventory");
        builder.HasKey(l => l.Id);

        builder
            .Property(l => l.Id)
            .HasConversion(id => id.Value, value => new LocationId(value))
            .ValueGeneratedNever();

        builder.Property(l => l.Code).HasMaxLength(Location.MaxCodeLength);
        builder.Property(l => l.Name).HasMaxLength(Location.MaxNameLength);
        builder.Property(l => l.Rank);
        builder.Property(l => l.Enabled);

        builder.HasIndex(l => l.Code).IsUnique();

        builder.Property(l => l.Version).HasColumnName("RowVersion").IsRowVersion();

        builder.Ignore(l => l.DomainEvents);
    }
}
