using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application;

namespace Payments.Infrastructure.Persistence;

/// <summary>What an order's customer agreed to pay beside its first payment (ADR-372).</summary>
/// <remarks>The amount is nullable because the proposal's end can arrive before its acceptance (§9.4).</remarks>
internal sealed class PaymentSupplementRowConfiguration : IEntityTypeConfiguration<PaymentSupplementRow>
{
    public void Configure(EntityTypeBuilder<PaymentSupplementRow> builder)
    {
        builder.ToTable("PaymentSupplements", "payments");

        builder.HasKey(r => new { r.OrderId, r.Sequence });
        builder.Property(r => r.OrderId).ValueGeneratedNever();
        builder.Property(r => r.Sequence).ValueGeneratedNever();
        builder.Property(r => r.Amount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
        builder.Property(r => r.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
    }
}
