using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Common.Infrastructure.Tracing;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Persistence;

internal sealed class ReceiptConfiguration : IEntityTypeConfiguration<Receipt>
{
    // The issuing worker's own columns, which no domain type has: ReceiptClaims alone writes them (ADR-357).
    internal const string Attempts = "Attempts";
    internal const string NextAttemptAt = "NextAttemptAt";
    internal const string LockedUntil = "LockedUntil";
    internal const string FirstAskedAt = "FirstAskedAt";
    internal const string FiscalChannel = "FiscalChannel";

    private const string ReceiptKey = "ReceiptId";

    public void Configure(EntityTypeBuilder<Receipt> builder)
    {
        builder.ToTable("Receipts", "receipts");

        builder.HasKey(r => r.Id);
        builder
            .Property(r => r.Id)
            .HasColumnName(ReceiptKey)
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

        builder.Property(r => r.FiscalReference).HasMaxLength(ReceiptLimits.MaxFiscalReferenceLength);
        builder.Property(r => r.VerificationUrl).HasMaxLength(ReceiptLimits.MaxVerificationLength);
        builder.Property(r => r.VerificationCode).HasMaxLength(ReceiptLimits.MaxVerificationLength);
        builder.Property(r => r.RefusalReason).HasMaxLength(OpenCode.MaxLength);

        builder.OwnsMany(
            r => r.Payments,
            payments =>
            {
                payments.ToTable("ReceiptPayments", "receipts");
                payments.WithOwner().HasForeignKey(ReceiptKey);
                payments.HasKey(ReceiptKey, nameof(ReceiptPayment.Reference));
                payments.Property(p => p.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength);
                payments.Property(p => p.Channel).HasMaxLength(PaymentLimits.MaxChannelNameLength).IsUnicode(false);
            });
        builder.Navigation(r => r.Payments).HasField("_payments").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property<int>(Attempts);
        builder.Property<DateTimeOffset>(NextAttemptAt).HasDefaultValueSql("SYSDATETIMEOFFSET()");
        builder.Property<DateTimeOffset?>(LockedUntil);
        builder.Property<DateTimeOffset?>(FirstAskedAt);
        builder.Property<string?>(FiscalChannel)
            .HasMaxLength(ReceiptLimits.MaxFiscalChannelNameLength)
            .IsUnicode(false);

        // The trace the receipt fell due in, for the pass that asks for it (§9.4).
        StagedTraceColumns.Map(builder);

        // One sale receipt an order and one for each refund, whatever the aggregate decided. Unfiltered, which EF's
        // default is not over a nullable column: the null that marks a sale's is then one of a kind too (ADR-354).
        builder.HasIndex(r => new { r.Order, r.RefundId }).IsUnique().HasFilter(null);

        // What the worker's claim seeks, and only the rows it can take.
        builder.HasIndex(NextAttemptAt).HasFilter($"[{nameof(Receipt.State)}] = N'{nameof(ReceiptState.Pending)}'");
    }
}
