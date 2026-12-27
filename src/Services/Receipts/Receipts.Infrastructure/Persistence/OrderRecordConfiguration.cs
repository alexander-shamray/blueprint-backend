using System.Text.Json;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Persistence;

internal sealed class OrderRecordConfiguration : IEntityTypeConfiguration<OrderRecord>
{
    private const string OrderKey = "OrderId";
    private const string RefundKey = "RefundId";
    private const int CurrencyLength = 3;
    private const int UnitLength = 3;

    // Ordering's own widths for what it publishes: a product's name, and a tax rate from zero to one.
    private const int ProductNameLength = 200;
    private const int TaxRatePrecision = 7;
    private const int TaxRateScale = 6;

    public void Configure(EntityTypeBuilder<OrderRecord> builder)
    {
        builder.ToTable("Orders", "receipts");

        builder.HasKey(o => o.Id);
        builder
            .Property(o => o.Id)
            .HasColumnName(OrderKey)
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();

        // The erasure seeks its subject here, so its range lock is the subject's keys and not every order's.
        builder.HasIndex(o => o.CustomerId);

        // Request ids as a JSON column, since no row is looked up by them (ADR-099).
        builder
            .Property(o => o.ErasedUnder)
            .HasConversion(
                ids => JsonSerializer.Serialize(ids, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<Guid>>(json, (JsonSerializerOptions?)null)!,
                new ValueComparer<IReadOnlyList<Guid>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, id) => HashCode.Combine(h, id)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)")
            .HasDefaultValueSql("N'[]'");

        // As above, and null where no packing named them (ADR-411).
        builder
            .Property(o => o.SupplementSequences)
            .HasConversion(
                sequences => JsonSerializer.Serialize(sequences, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<int>>(json, (JsonSerializerOptions?)null),
                new ValueComparer<IReadOnlyList<int>?>(
                    (a, b) => a == b || (a != null && b != null && a.SequenceEqual(b)),
                    v => v == null ? 0 : v.Aggregate(0, (h, s) => HashCode.Combine(h, s)),
                    v => v == null ? null : v.ToList()))
            .HasColumnType("nvarchar(max)");

        // Every figure is null until the order is packed: a payment's event may be the first to come.
        builder.Property(o => o.Currency).HasMaxLength(CurrencyLength);
        builder.Property(o => o.Total).HasColumnName("TotalAmount");
        builder.Property(o => o.Subtotal).HasColumnName("SubtotalAmount");
        builder.Property(o => o.DiscountTotal).HasColumnName("DiscountAmount");
        builder.Property(o => o.ChargesTotal).HasColumnName("ChargesAmount");
        builder.Property(o => o.TaxTotal).HasColumnName("TaxAmount");

        // The default is for a version from before the column, which names it in no insert (§7.4).
        builder.Property(o => o.LastEventAt).HasDefaultValueSql("SYSDATETIMEOFFSET()");

        // What the retention pass seeks (ADR-053).
        builder.HasIndex(o => o.LastEventAt);

        builder.Property(o => o.Version).HasColumnName("RowVersion").IsRowVersion();
        builder.Ignore(o => o.DomainEvents);

        builder.OwnsMany(
            o => o.Lines,
            lines =>
            {
                lines.ToTable("OrderLines", "receipts");
                lines.WithOwner().HasForeignKey(OrderKey);
                lines.HasKey(OrderKey, nameof(PackedLine.LineId));

                // Ordering's id: taken for a generated key, a line joining a known order is updated, not inserted.
                lines.Property(l => l.LineId).ValueGeneratedNever();
                lines.Property(l => l.ProductName).HasMaxLength(ProductNameLength);
                lines.Property(l => l.Unit).HasMaxLength(UnitLength);
                lines.Property(l => l.Quantity).HasQuantityPrecision();
                lines.Property(l => l.TaxCategory).HasMaxLength(OpenCode.MaxLength);
                lines.Property(l => l.TaxRate).HasPrecision(TaxRatePrecision, TaxRateScale);
            });
        builder.Navigation(o => o.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(
            o => o.Charges,
            charges =>
            {
                charges.ToTable("OrderCharges", "receipts");
                charges.WithOwner().HasForeignKey(OrderKey);
                charges.HasKey(OrderKey, nameof(PackedCharge.Kind));
                charges.Property(c => c.Kind).HasMaxLength(OpenCode.MaxLength);
                charges.Property(c => c.TaxCategory).HasMaxLength(OpenCode.MaxLength);
                charges.Property(c => c.TaxRate).HasPrecision(TaxRatePrecision, TaxRateScale);
            });
        builder.Navigation(o => o.Charges).HasField("_charges").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(
            o => o.Captures,
            captures =>
            {
                captures.ToTable("OrderCaptures", "receipts");
                captures.WithOwner().HasForeignKey(OrderKey);
                captures.HasKey(OrderKey, nameof(Capture.Reference));
                captures.Property(c => c.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength);
                captures.Property(c => c.Currency).HasMaxLength(CurrencyLength);
                captures.Property(c => c.Channel).HasMaxLength(PaymentLimits.MaxChannelNameLength).IsUnicode(false);

                // The default is for a version from before the column, which names it in no insert (§7.4).
                captures.Property(c => c.Returning).HasDefaultValue(0m);
            });
        builder.Navigation(o => o.Captures).HasField("_captures").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(
            o => o.Refunds,
            refunds =>
            {
                refunds.ToTable("OrderRefunds", "receipts");
                refunds.WithOwner().HasForeignKey(OrderKey);
                refunds.HasKey(OrderKey, nameof(Refund.Id));
                refunds.Property(r => r.Id).HasColumnName(RefundKey).ValueGeneratedNever();
                refunds.Property(r => r.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength);
                refunds.Property(r => r.Currency).HasMaxLength(CurrencyLength);
                refunds.Property(r => r.Channel).HasMaxLength(PaymentLimits.MaxChannelNameLength).IsUnicode(false);

                refunds.OwnsMany(
                    r => r.Lines,
                    lines =>
                    {
                        lines.ToTable("OrderRefundLines", "receipts");
                        lines.WithOwner().HasForeignKey(OrderKey, RefundKey);
                        lines.HasKey(OrderKey, RefundKey, nameof(RefundLine.LineId));
                        lines.Property(l => l.LineId).ValueGeneratedNever();
                        lines.Property(l => l.Quantity).HasQuantityPrecision();
                    });
                refunds.Navigation(r => r.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
            });
        builder.Navigation(o => o.Refunds).HasField("_refunds").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
