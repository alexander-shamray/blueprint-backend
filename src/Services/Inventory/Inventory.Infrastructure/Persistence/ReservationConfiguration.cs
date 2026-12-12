using System.Text.Json;
using Common.Infrastructure.Persistence;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Inventory.Infrastructure.Persistence;

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> builder)
    {
        builder.ToTable("Reservations", "inventory");

        builder.HasKey(r => r.Id);
        builder
            .Property(r => r.Id)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();

        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.UpdatedAt).IsRequired();
        builder.Property(r => r.DespatchedUnreservedAt);
        builder.Property<bool>("UnreservedCounted").HasDefaultValue(false);

        // The failed reserve's answer has to be repeatable (ADR-024), so the
        // ids it named are kept with the row. A JSON column rather than a
        // table: nothing queries by them.
        PropertyBuilder<List<ProductId>> unavailable = builder
            .Property<List<ProductId>>("_unavailable")
            .HasColumnName("UnavailableProductIds")
            .HasConversion(
                ids => JsonSerializer.Serialize(ids.Select(id => id.Value), (JsonSerializerOptions?)null),
                json =>
                    JsonSerializer
                        .Deserialize<List<Guid>>(json, (JsonSerializerOptions?)null)!
                        .Select(value => new ProductId(value))
                        .ToList())
            .HasColumnType("nvarchar(max)");

        // EF snapshots a mutable list by reference without a comparer, so an
        // in-place change on a loaded row would vanish from change detection.
        unavailable.Metadata.SetValueComparer(
            new ValueComparer<List<ProductId>>(
                (a, b) => a!.SequenceEqual(b!),
                v => v.Aggregate(0, (h, id) => HashCode.Combine(h, id)),
                v => v.ToList()));

        builder.Property(r => r.Version).HasColumnName("RowVersion").IsRowVersion();
        builder.Ignore(r => r.DomainEvents);
        builder.Ignore(r => r.UnavailableProductIds);
        builder.Ignore(r => r.OpenLines);

        builder.OwnsMany(
            r => r.Lines,
            lines =>
            {
                lines.ToTable("ReservationLines", "inventory");
                lines.WithOwner().HasForeignKey("OrderId");
                lines
                    .Property(l => l.ProductId)
                    .HasConversion(id => id.Value, value => new ProductId(value));
                lines.HasKey("OrderId", nameof(ReservationLine.ProductId));
                lines.Property(l => l.Quantity).IsRequired().HasQuantityPrecision();
                lines
                    .Property(l => l.LocationId)
                    .HasConversion(
                        new ValueConverter<LocationId, Guid>(id => id.Value, value => new LocationId(value)));
                lines.Property(l => l.Settled).HasDefaultValue(false);
            });
        builder.Navigation(r => r.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Kept as long as the row (ADR-048), and each one claimed once by its counter (§13.3, ADR-320).
        builder.OwnsMany(
            r => r.Shortfalls,
            shortfalls =>
            {
                shortfalls.ToTable("ReservationShortfalls", "inventory");
                shortfalls.WithOwner().HasForeignKey("OrderId");
                shortfalls
                    .Property(s => s.ProductId)
                    .HasConversion(id => id.Value, value => new ProductId(value));
                shortfalls.HasKey(
                    "OrderId",
                    nameof(ReservationShortfall.Revision),
                    nameof(ReservationShortfall.ProductId));
                shortfalls.Property(s => s.Quantity).IsRequired().HasQuantityPrecision();
                shortfalls.Property<bool>("Counted").HasDefaultValue(false);
            });
        builder
            .Navigation(r => r.Shortfalls)
            .HasField("_shortfalls")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
