using Common.Contracts.Payments.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application;
using Payments.Application.Provider;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Persistence;

internal sealed class PaymentNotificationConfiguration : IEntityTypeConfiguration<PaymentNotification>
{
    public void Configure(EntityTypeBuilder<PaymentNotification> builder)
    {
        builder.ToTable("PaymentNotifications", "payments");

        // ADR-236: the key is what makes a repeat a repeat. Binary, so two ids that differ by case are two events.
        builder.HasKey(n => new { n.Channel, n.EventId });
        builder
            .Property(n => n.Channel)
            .HasMaxLength(ProviderLimits.MaxChannelNameLength)
            .IsUnicode(false)
            .UseCollation("Latin1_General_BIN2");
        builder
            .Property(n => n.EventId)
            .HasMaxLength(PaymentLimits.MaxReferenceLength)
            .UseCollation("Latin1_General_BIN2");

        builder.Property(n => n.OrderId).HasConversion(id => id.Value, value => new OrderId(value));
        builder.Property(n => n.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength);
        builder.Property(n => n.Kind).HasMaxLength(32).IsUnicode(false);
        builder.Property(n => n.Amount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
        builder.Property(n => n.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(n => n.Outcome).HasMaxLength(NotificationOutcomes.MaxLength).IsUnicode(false);

        // What a purge by age will read; the purge itself is the worker's.
        builder.HasIndex(n => n.ReceivedAt).HasDatabaseName("IX_PaymentNotifications_ReceivedAt");
    }
}
