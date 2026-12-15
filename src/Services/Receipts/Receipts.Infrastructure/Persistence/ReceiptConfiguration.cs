using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Persistence;

internal sealed class ReceiptConfiguration : IEntityTypeConfiguration<Receipt>
{
    public void Configure(EntityTypeBuilder<Receipt> builder)
    {
        builder.ToTable("Receipts", "receipts");

        builder.HasKey(r => r.Id);
        builder
            .Property(r => r.Id)
            .HasColumnName("ReceiptId")
            .HasConversion(id => id.Value, value => new ReceiptId(value))
            .ValueGeneratedNever();

        builder
            .Property(r => r.Order)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value));

        // By name, never by number, or inserting a member reinterprets every row (§7.2).
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Currency).HasMaxLength(3);

        // One sale receipt an order and one for each refund, whatever the aggregate decided. Unfiltered, which EF's
        // default is not over a nullable column: the null that marks a sale's is then one of a kind too (ADR-354).
        builder.HasIndex(r => new { r.Order, r.RefundId }).IsUnique().HasFilter(null);
    }
}
