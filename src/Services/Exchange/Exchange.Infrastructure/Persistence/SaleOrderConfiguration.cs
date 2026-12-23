using System.Text.Json;
using Exchange.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class SaleOrderConfiguration : IEntityTypeConfiguration<SaleOrder>
{
    public void Configure(EntityTypeBuilder<SaleOrder> builder)
    {
        builder.ToTable("SaleOrders", "exchange");
        builder.HasKey(o => o.Id);
        builder
            .Property(o => o.Id)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();

        // A JSON column, since no row is looked up by what is in it and it is written and forgotten whole.
        builder
            .Property(o => o.Packed)
            .HasConversion(
                sale => JsonSerializer.Serialize(sale, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<PackedSale>(json, (JsonSerializerOptions?)null)!)
            .HasColumnType("nvarchar(max)");

        builder.Property(o => o.Version).HasColumnName("RowVersion").IsRowVersion();
        builder.Ignore(o => o.DomainEvents);

        builder.HasMany(o => o.Documents).WithOne().HasForeignKey(d => d.Order).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(o => o.Documents).HasField("_documents").UsePropertyAccessMode(PropertyAccessMode.Field);

        // What the worker writes documents of, and only those.
        builder.HasIndex(o => o.PackedAt).HasFilter("[AwaitsDocuments] = 1");
    }
}
