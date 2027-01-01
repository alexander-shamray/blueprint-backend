// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>OrderRefunds</c> table, configured in a class as §7.2 asks; found by the assembly scan.</summary>
internal sealed class OrderRefundRowConfiguration : IEntityTypeConfiguration<OrderRefundRow>
{
    public void Configure(EntityTypeBuilder<OrderRefundRow> builder)
    {
        builder.ToTable("OrderRefunds", BffSchema.Name);

        // By the refund, so a second delivery of one adds nothing and a second refund adds itself (ADR-258).
        builder.HasKey(r => new { r.OrderId, r.RefundId });
        builder.Property(r => r.RefundId).ValueGeneratedNever();

        // Cascade, so erasing a buyer's orders takes their refunds in the same statement.
        builder
            .HasOne<OrderRow>()
            .WithMany()
            .HasForeignKey(r => r.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
