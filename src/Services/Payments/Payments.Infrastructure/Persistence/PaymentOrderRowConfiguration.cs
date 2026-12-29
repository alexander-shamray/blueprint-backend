using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application;
using Payments.Application.Provider;

namespace Payments.Infrastructure.Persistence;

/// <summary><see cref="SqlPaymentOrderStore"/>'s table, nullable since either event can come first (§9.4).</summary>
internal sealed class PaymentOrderRowConfiguration : IEntityTypeConfiguration<PaymentOrderRow>
{
    public void Configure(EntityTypeBuilder<PaymentOrderRow> builder)
    {
        builder.ToTable("PaymentOrders", "payments");

        builder.HasKey(r => r.OrderId);
        builder.Property(r => r.OrderId).ValueGeneratedNever();

        // The erasure seeks its subject here, so its range lock is the subject's keys and the gap to the next, not
        // every customer's orders.
        builder.HasIndex(r => r.CustomerId);

        builder.Property(r => r.TotalAmount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);

        // No backfill: a row without it was placed when the amount was the total, which its reader takes (ADR-315).
        builder.Property(r => r.AuthorisationAmount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);

        // A row from before the column, and one an event other than a repricing inserts, is on its first attempt.
        builder.Property(r => r.Attempt).HasDefaultValue(1);

        // char(3), not nvarchar(3): three ASCII letters by contract.
        builder.Property(r => r.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);

        // As the intent keeps it; null, on a row from before the column too, is the default at the opening.
        builder.Property(r => r.Channel).HasMaxLength(ProviderLimits.MaxChannelNameLength).IsUnicode(false);

        // The requests the order was placed under, as a JSON array; an erasure by one of them leaves it (ADR-141).
        builder.Property(r => r.ErasedUnder).HasColumnType("nvarchar(max)").HasDefaultValueSql("N'[]'");
    }
}
