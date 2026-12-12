using Common.Infrastructure.Persistence;
using Inventory.Domain.Locations;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence;

internal sealed class StockItemConfiguration : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> builder)
    {
        builder.ToTable("StockItems", "inventory");

        builder.HasKey(s => s.Id);

        builder
            .Property(s => s.Id)
            .HasColumnName("ProductId")
            .HasConversion(id => id.Value, value => new ProductId(value))
            .ValueGeneratedNever();

        builder.Property(s => s.Available).IsRequired().HasQuantityPrecision();
        builder.Property(s => s.UpdatedAt).IsRequired();

        // §7.3: the ledger's statements write every column here and never load the entity; the row is loaded only
        // after them, to announce what they left.
        builder.Property(s => s.Version).HasColumnName("RowVersion").IsRowVersion();

        builder.Ignore(s => s.DomainEvents);

        builder.OwnsMany(
            s => s.Locations,
            locations =>
            {
                locations.ToTable("LocationStocks", "inventory");
                locations.WithOwner().HasForeignKey("ProductId");
                locations
                    .Property(l => l.LocationId)
                    .HasConversion(id => id.Value, value => new LocationId(value));
                locations.HasKey("ProductId", nameof(LocationStock.LocationId));
                locations.Property(l => l.Committed).IsRequired().HasQuantityPrecision();

                // By how much the last import left it short, claimed once by its counter (§13.3, ADR-332).
                locations.Property<decimal>("Shortfall").HasDefaultValue(0m).HasQuantityPrecision();
                locations.Property<bool>("ShortfallCounted").HasDefaultValue(false);
            });
        builder.Navigation(s => s.Locations).HasField("_locations").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(
            s => s.Batches,
            batches =>
            {
                batches.ToTable("StockBatches", "inventory");
                batches.WithOwner().HasForeignKey("ProductId");
                batches
                    .Property(b => b.LocationId)
                    .HasConversion(id => id.Value, value => new LocationId(value));
                batches.Property(b => b.BatchCode).HasMaxLength(StockBatch.MaxBatchCodeLength);
                batches.HasKey("ProductId", nameof(StockBatch.LocationId), nameof(StockBatch.BatchCode));
                batches.Property(b => b.OnHand).IsRequired().HasQuantityPrecision();
                batches.Property(b => b.Expiry);
                batches.Property(b => b.SellableUntil);

                // The last snapshot that named the batch; the ledger's SQL alone reads and writes it (ADR-332).
                batches.Property<Guid?>("SnapshotId");

                // The expiry sweep's seek (ADR-328): only a batch that will stop being sellable is in it.
                batches.HasIndex(b => b.SellableUntil).HasFilter("[SellableUntil] IS NOT NULL");
            });
        builder.Navigation(s => s.Batches).HasField("_batches").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
