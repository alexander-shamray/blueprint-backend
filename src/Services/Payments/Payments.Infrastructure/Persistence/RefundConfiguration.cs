using Common.Contracts.Payments.V1;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application;
using Payments.Application.Provider;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Infrastructure.Persistence;

internal sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    private const string RefundKey = "RefundId";

    public void Configure(EntityTypeBuilder<Refund> builder)
    {
        builder.ToTable("Refunds", "payments");

        // ADR-258: keyed by the refund, since an order may hold several; the order was the key before.
        builder.HasKey(r => r.Id);
        builder
            .Property(r => r.Id)
            .HasColumnName(RefundKey)
            .HasConversion(id => id.Value, value => new RefundId(value))
            .ValueGeneratedNever();

        builder
            .Property(r => r.Order)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value));

        // ADR-372: the payment it returns, whose key the two are; the default is an order's first.
        builder.Property(r => r.Sequence).HasDefaultValue(0).ValueGeneratedNever();
        builder.Ignore(r => r.Payment);

        // §7.2: enums a reader of the database should be able to name; the claim's SQL names Status too.
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(8).IsUnicode(false);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);

        // The intent's width, since a refund carries the intent's reference.
        builder.Property(r => r.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength).IsRequired();
        builder.Property(r => r.Amount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
        builder.Property(r => r.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(r => r.Reason).HasMaxLength(ProviderLimits.MaxReasonLength).IsRequired();
        builder.Property(r => r.FailureReason).HasMaxLength(ProviderLimits.MaxReasonLength);

        // ADR-406: the default is a row of the release before, whose provider had answered when it was saved.
        builder.Property(r => r.AwaitsAnswer).HasDefaultValue(false).ValueGeneratedNever();

        // ADR-258: the column keeps the name the version before reads (§7.4); its rename is the release after's.
        builder.Property(r => r.RequestedAt).HasColumnName("VoidedAt").IsRequired();

        // An order's refunds are summed under its lock, and the reconciliation claim asks for an accepted one.
        builder.HasIndex(r => r.Order).HasDatabaseName("IX_Refunds_OrderId");

        // ADR-260: the overdue gauge counts accepted refunds by age, and the table is never purged.
        builder
            .HasIndex(r => r.RequestedAt)
            .HasFilter("[Status] = 'Accepted'")
            .HasDatabaseName("IX_Refunds_Accepted");

        // Kept, since an accepted refund publishes them only once it settles (ADR-361).
        builder.OwnsMany(
            r => r.Lines,
            lines =>
            {
                lines.ToTable("RefundLines", "payments");
                lines.WithOwner().HasForeignKey(RefundKey);
                lines.HasKey(RefundKey, nameof(RefundLine.LineId));
                lines.Property(l => l.LineId).ValueGeneratedNever();
                lines.Property(l => l.Quantity).HasQuantityPrecision();
                lines.Property(l => l.Amount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
            });
        builder.Navigation(r => r.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);

        // No rowversion: a refund is no root, and every writer of one holds its order's lock (ADR-258).
        builder.Ignore(r => r.DomainEvents);
    }
}
